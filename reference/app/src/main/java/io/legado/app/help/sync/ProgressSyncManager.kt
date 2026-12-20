package io.legado.app.help.sync

import io.legado.app.constant.AppLog
import io.legado.app.constant.EventBus
import io.legado.app.constant.PreferKey
import io.legado.app.data.appDb
import io.legado.app.data.entities.Book
import io.legado.app.help.config.AppConfig
import io.legado.app.model.ReadBook
import io.legado.app.utils.GSON
import io.legado.app.utils.getPrefString
import io.legado.app.utils.postEvent
import io.legado.app.utils.putPrefString
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import splitties.init.appCtx
import java.text.Normalizer
import java.util.UUID
import kotlin.math.max

/**
 * 阅读进度实时同步管理器（Android 手机版）。
 *
 * 机制（与 PC 端 LegadoPC.Core.Sync.ProgressSyncService 对等）：
 *  - 启动时拉取服务端全量快照，按 (书名,作者) 匹配本地书架，chapterTime 更新者胜出并写回本地数据库；
 *  - 之后保持 /events 长轮询，服务端一有更新立即应用到本地；若该书正在阅读中则实时跳转（ReadBook.applyRemoteProgress）；
 *  - 本机翻页 / 换章（ReadBook.saveRead）后去抖 600ms 推送本机进度；
 *  - 手机端 durChapterPos 为章内字符偏移，统一换算为千分比 0..1000 与 PC 互通（按章节正文长度换算），
 *    换算所需的远端千分比位置暂存于 SharedPreferences，打开对应章节时再精确落位。
 */
object ProgressSyncManager {
    private const val DEFAULT_ENABLED = true
    private const val MAX_WAIT_SECONDS = 25

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val lock = Any()

    private var loopJob: Job? = null
    private var flushJob: Job? = null
    private var flushGen = 0
    private var client: ProgressSyncClient? = null
    private var needSnapshot = true
    @Volatile
    private var since: Long = 0L

    private val pending = LinkedHashMap<String, SyncProgressItem>()
    private var lastPermilleCache: HashMap<String, Int>? = null
    private var pendingPosCache: HashMap<String, PendingPos>? = null

    @Volatile
    var statusText: String = "实时同步未启用"
        private set
    @Volatile
    var connected: Boolean = false
        private set
    @Volatile
    var lastSyncAt: Long = 0L
        private set
    @Volatile
    var devices: List<SyncDeviceInfo> = emptyList()
        private set

    data class PendingPos(
        val chapterIndex: Int = 0,
        val permille: Int = 0,
        val chapterTime: Long = 0L,
    )

    // ------------------------------------------------------------------ 配置

    fun enabled(): Boolean = appCtx.getPrefString(PreferKey.syncRealtimeEnabled, null)?.toBoolean() ?: DEFAULT_ENABLED

    fun serverUrl(): String {
        val v = appCtx.getPrefString(PreferKey.syncRealtimeUrl, null)
        return if (v.isNullOrBlank()) ProgressSyncClient.DEFAULT_SERVER_URL else v.trim()
    }

    fun token(): String = appCtx.getPrefString(PreferKey.syncRealtimeToken, null)?.trim().orEmpty()

    fun certFingerprint(): String {
        val v = appCtx.getPrefString(PreferKey.syncRealtimeCertFp, null)
        return if (v == null) ProgressSyncClient.DEFAULT_CERT_FINGERPRINT else v.trim()
    }

    private fun configuredDeviceName(): String = appCtx.getPrefString(PreferKey.syncRealtimeDeviceName, null)?.trim().orEmpty()

    fun deviceName(): String = configuredDeviceName().ifEmpty { android.os.Build.MODEL ?: "Android" }

    fun deviceId(): String {
        val existing = appCtx.getPrefString(PreferKey.syncRealtimeDeviceId, null)
        if (!existing.isNullOrBlank()) return existing
        synchronized(lock) {
            val again = appCtx.getPrefString(PreferKey.syncRealtimeDeviceId, null)
            if (!again.isNullOrBlank()) return again
            val id = UUID.randomUUID().toString().replace("-", "")
            appCtx.putPrefString(PreferKey.syncRealtimeDeviceId, id)
            return id
        }
    }

    // ------------------------------------------------------------------ 纯函数工具

    /** 书目标识归一化：NFC + 去除全部空白 + 小写（与服务端 normalize_text、PC 端 NormalizeText 一致）。 */
    fun normalize(value: String?): String {
        if (value.isNullOrEmpty()) return ""
        val nfc = Normalizer.normalize(value, Normalizer.Form.NFC)
        val sb = StringBuilder(nfc.length)
        for (ch in nfc) {
            if (ch.isWhitespace()) continue
            sb.append(ch.lowercaseChar())
        }
        return sb.toString()
    }

    /** 字符偏移 → 章内千分比。 */
    fun toPermille(charPos: Int, chapterCharLength: Int): Int {
        if (chapterCharLength <= 0) return 0
        return ((charPos.toLong() * 1000L) / chapterCharLength).toInt().coerceIn(0, 1000)
    }

    /** 章内千分比 → 字符偏移（chapterCharLength<=0 时返回 0）。 */
    fun convertPermille(permille: Int, chapterCharLength: Int): Int {
        if (chapterCharLength <= 0) return 0
        return ((permille.coerceIn(0, 1000).toLong() * chapterCharLength) / 1000L).toInt()
            .coerceIn(0, max(0, chapterCharLength - 1))
    }

    // ------------------------------------------------------------------ 生命周期

    /** 按当前设置重启同步循环（App 启动、设置变更时调用）。 */
    fun restart() {
        loopJob?.cancel()
        loopJob = null
        client = null
        connected = false
        needSnapshot = true
        since = 0L
        synchronized(lock) { pending.clear() }
        if (!enabled()) {
            setStatus("实时同步未启用", false)
            return
        }
        if (token().isEmpty()) {
            setStatus("未配置同步密钥", false)
            return
        }
        val c = try {
            ProgressSyncClient(serverUrl(), token(), certFingerprint())
        } catch (e: Exception) {
            setStatus("同步配置有误：${e.message}", false)
            return
        }
        client = c
        setStatus("正在连接同步服务器…", false)
        loopJob = scope.launch { runLoop(c) }
    }

    private suspend fun runLoop(c: ProgressSyncClient) {
        var backoff = 2000L
        while (scope.isActive && loopJob?.isActive == true) {
            try {
                if (needSnapshot) {
                    setStatus("正在连接同步服务器…", false)
                    val snap = c.pull(0)
                    since = snap.seq
                    needSnapshot = false
                    applyRemoteItems(snap.items.orEmpty())
                    pushBooks(c, collectBooksToPush(snap.items.orEmpty()))
                    refreshDevices(c)
                    backoff = 2000L
                    touch()
                    setStatus(buildConnectedStatus(), true)
                    continue
                }
                flushPending(c)
                val ev = c.waitEvents(since, deviceId(), deviceName(), "android", MAX_WAIT_SECONDS)
                if (ev.reset) {
                    since = 0L
                    needSnapshot = true
                    continue
                }
                if (ev.seq > since) since = ev.seq
                if (!ev.items.isNullOrEmpty()) {
                    applyRemoteItems(ev.items)
                    refreshDevices(c)
                    touch()
                }
                setStatus(buildConnectedStatus(), true)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                needSnapshot = true
                setStatus("同步出错：${e.message ?: e.javaClass.simpleName}（将自动重试）", false)
                try {
                    delay(backoff)
                } catch (ce: CancellationException) {
                    throw ce
                }
                backoff = (backoff * 2).coerceAtMost(30000L)
            }
        }
    }

    private fun buildConnectedStatus(): String {
        val n = devices.size
        return if (n > 0) "已连接 · 实时同步中 · $n 台设备" else "已连接 · 实时同步中"
    }

    private fun setStatus(text: String, isConnected: Boolean?) {
        val changed = statusText != text || (isConnected != null && connected != isConnected)
        statusText = text
        if (isConnected != null) connected = isConnected
        if (changed) {
            try {
                postEvent(EventBus.SYNC_STATUS, text)
            } catch (_: Exception) {
            }
        }
    }

    private fun touch() {
        lastSyncAt = System.currentTimeMillis()
    }

    private suspend fun refreshDevices(c: ProgressSyncClient) {
        try {
            val st = c.status()
            devices = st.devices.orEmpty()
        } catch (e: CancellationException) {
            throw e
        } catch (_: Exception) {
        }
    }

    // ------------------------------------------------------------------ 本地进度 → 推送

    /**
     * ReadBook.saveRead 落盘后调用（任意线程）。
     * charPos 为章节内字符偏移，chapterCharLength 为当前章节正文总长（未知/<=0 时忽略本次上报）。
     */
    fun onLocalSave(book: Book, charPos: Int, chapterCharLength: Int) {
        if (!enabled() || token().isEmpty()) return
        if (chapterCharLength <= 0) return
        if (book.durChapterTime <= 0) return
        val permille = toPermille(charPos, chapterCharLength)
        putLastPermille(book.bookUrl, permille)
        removePendingPos(book.bookUrl)
        val item = SyncProgressItem(
            name = book.name,
            author = book.author,
            bookUrl = book.bookUrl,
            chapterIndex = book.durChapterIndex.coerceAtLeast(0),
            chapterTitle = book.durChapterTitle ?: "",
            chapterPos = permille,
            chapterTime = book.durChapterTime,
            totalChapters = book.totalChapterNum,
            deviceId = deviceId(),
            deviceName = deviceName(),
        )
        val gen: Int
        synchronized(lock) {
            pending[book.bookUrl] = item
            flushGen++
            gen = flushGen
        }
        flushJob?.cancel()
        flushJob = scope.launch {
            try {
                delay(600)
            } catch (e: CancellationException) {
                return@launch
            }
            synchronized(lock) { if (gen != flushGen) return@launch }
            val c = client
            if (c != null && loopJob?.isActive == true) {
                try {
                    flushPending(c)
                } catch (e: CancellationException) {
                    throw e
                } catch (_: Exception) {
                    // 推送失败保留 pending，由同步循环重试
                }
            }
        }
    }

    private suspend fun flushPending(c: ProgressSyncClient) {
        val items = synchronized(lock) {
            if (pending.isEmpty()) return
            pending.values.toList()
        }
        val resp = c.push(deviceId(), deviceName(), "android", items)
        if (resp.seq > since) since = resp.seq
        synchronized(lock) {
            for (sent in items) {
                val cur = pending[sent.bookUrl]
                if (cur != null && cur.chapterTime == sent.chapterTime && cur.chapterPos == sent.chapterPos) {
                    pending.remove(sent.bookUrl)
                }
            }
        }
        for (r in resp.results.orEmpty()) {
            val rec = r.record ?: continue
            if (rec.deviceId.isNotEmpty() && rec.deviceId == deviceId()) continue
            val book = findBook(rec) ?: continue
            if (rec.chapterTime > book.durChapterTime) {
                applyRemoteRecord(book, rec)
            }
        }
        touch()
    }

    private fun collectBooksToPush(snapshot: List<SyncProgressItem>): List<Book> {
        val remote = HashMap<String, Long>()
        for (r in snapshot) {
            if (r.name.isBlank()) continue
            val k = normalize(r.name) + "|" + normalize(r.author)
            val old = remote[k]
            if (old == null || r.chapterTime > old) remote[k] = r.chapterTime
        }
        return try {
            appDb.bookDao.all.filter { b ->
                b.durChapterTime > 0 && (remote[normalize(b.name) + "|" + normalize(b.author)] ?: Long.MIN_VALUE) < b.durChapterTime
            }
        } catch (_: Exception) {
            emptyList()
        }
    }

    private suspend fun pushBooks(c: ProgressSyncClient, books: List<Book>) {
        if (books.isEmpty()) return
        val items = books.map { b ->
            SyncProgressItem(
                name = b.name,
                author = b.author,
                bookUrl = b.bookUrl,
                chapterIndex = b.durChapterIndex.coerceAtLeast(0),
                chapterTitle = b.durChapterTitle ?: "",
                chapterPos = lastPermille(b.bookUrl),
                chapterTime = b.durChapterTime,
                totalChapters = b.totalChapterNum,
                deviceId = deviceId(),
                deviceName = deviceName(),
            )
        }
        val resp = c.push(deviceId(), deviceName(), "android", items)
        if (resp.seq > since) since = resp.seq
        for (r in resp.results.orEmpty()) {
            val rec = r.record ?: continue
            if (rec.deviceId.isNotEmpty() && rec.deviceId == deviceId()) continue
            val book = findBook(rec) ?: continue
            if (rec.chapterTime > book.durChapterTime) {
                applyRemoteRecord(book, rec)
            }
        }
        touch()
    }

    // ------------------------------------------------------------------ 远端 → 本地

    private fun findBook(item: SyncProgressItem): Book? {
        val n = normalize(item.name)
        val a = normalize(item.author)
        if (n.isEmpty()) return null
        return try {
            appDb.bookDao.all.firstOrNull { normalize(it.name) == n && normalize(it.author) == a }
        } catch (_: Exception) {
            null
        }
    }

    private suspend fun applyRemoteItems(items: List<SyncProgressItem>) {
        val myId = deviceId()
        for (item in items) {
            if (item.name.isBlank()) continue
            if (item.deviceId.isNotEmpty() && item.deviceId == myId) continue
            val book = findBook(item) ?: continue
            if (item.chapterTime <= book.durChapterTime) continue
            applyRemoteRecord(book, item)
        }
    }

    private suspend fun applyRemoteRecord(book: Book, record: SyncProgressItem) {
        val idx = record.chapterIndex.coerceAtLeast(0)
        val permille = record.chapterPos.coerceIn(0, 1000)
        putPendingPos(book.bookUrl, idx, permille, record.chapterTime)
        putLastPermille(book.bookUrl, permille)
        val open = ReadBook.book
        if (open != null && open.bookUrl == book.bookUrl && ReadBook.callBack != null) {
            // 正在阅读的书：交给 ReadBook 实时跳转（按当前章节长度精确换算位置）
            withContext(Dispatchers.Main) { ReadBook.applyRemoteProgress(record) }
            return
        }
        // 未打开的书：写入数据库，位置在下次打开章节时由 pending 千分比精确换算
        book.durChapterIndex = idx
        if (!record.chapterTitle.isNullOrBlank()) book.durChapterTitle = record.chapterTitle
        book.durChapterPos = 0
        book.durChapterTime = record.chapterTime
        appDb.bookDao.update(book)
        try {
            postEvent(EventBus.BOOKSHELF_REFRESH, "")
        } catch (_: Exception) {
        }
    }

    // ------------------------------------------------------------------ pending 千分比 / 最近千分比 持久化

    private fun loadLastPermille(): HashMap<String, Int> {
        lastPermilleCache?.let { return it }
        val map = HashMap<String, Int>()
        try {
            val json = appCtx.getPrefString(PreferKey.syncRealtimeLastPermille, null)
            if (!json.isNullOrBlank()) {
                val raw: Map<String, Double>? = GSON.fromJson(json, Map::class.java) as? Map<String, Double>
                raw?.forEach { (k, v) -> map[k] = v.toInt() }
            }
        } catch (_: Exception) {
        }
        lastPermilleCache = map
        return map
    }

    fun lastPermille(bookUrl: String): Int = synchronized(lock) { loadLastPermille()[bookUrl] ?: 0 }

    private fun putLastPermille(bookUrl: String, permille: Int) {
        synchronized(lock) {
            val map = loadLastPermille()
            map[bookUrl] = permille.coerceIn(0, 1000)
            try {
                appCtx.putPrefString(PreferKey.syncRealtimeLastPermille, GSON.toJson(map))
            } catch (_: Exception) {
            }
        }
    }

    private fun loadPendingPos(): HashMap<String, PendingPos> {
        pendingPosCache?.let { return it }
        val map = HashMap<String, PendingPos>()
        try {
            val json = appCtx.getPrefString(PreferKey.syncRealtimePendingPos, null)
            if (!json.isNullOrBlank()) {
                val type = object : com.google.gson.reflect.TypeToken<HashMap<String, PendingPos>>() {}.type
                val raw: HashMap<String, PendingPos>? = GSON.fromJson(json, type)
                raw?.let { map.putAll(it) }
            }
        } catch (_: Exception) {
        }
        pendingPosCache = map
        return map
    }

    private fun savePendingPos() {
        try {
            appCtx.putPrefString(PreferKey.syncRealtimePendingPos, GSON.toJson(pendingPosCache ?: emptyMap<String, PendingPos>()))
        } catch (_: Exception) {
        }
    }

    fun putPendingPos(bookUrl: String, chapterIndex: Int, permille: Int, chapterTime: Long) {
        synchronized(lock) {
            loadPendingPos()[bookUrl] = PendingPos(chapterIndex.coerceAtLeast(0), permille.coerceIn(0, 1000), chapterTime)
            savePendingPos()
        }
    }

    /** 读取待应用的远端千分比位置（仅当章节索引匹配时返回 permille）。 */
    fun peekPendingPermille(bookUrl: String, chapterIndex: Int): Int? = synchronized(lock) {
        val p = loadPendingPos()[bookUrl] ?: return null
        if (p.chapterIndex == chapterIndex) p.permille else null
    }

    fun consumePendingPos(bookUrl: String, chapterIndex: Int) {
        synchronized(lock) {
            val map = loadPendingPos()
            val p = map[bookUrl] ?: return
            if (p.chapterIndex == chapterIndex) {
                map.remove(bookUrl)
                savePendingPos()
            }
        }
    }

    private fun removePendingPos(bookUrl: String) {
        synchronized(lock) {
            val map = loadPendingPos()
            if (map.remove(bookUrl) != null) savePendingPos()
        }
    }

    // ------------------------------------------------------------------ 手动操作（设置页）

    /** 立即同步：拉取全量并合并、推送本机已读进度、刷新设备列表。返回可展示的结果文本。 */
    suspend fun manualSync(): String = withContext(Dispatchers.IO) {
        if (!enabled()) return@withContext "实时同步未启用"
        if (token().isEmpty()) return@withContext "未配置同步密钥"
        try {
            val c = ProgressSyncClient(serverUrl(), token(), certFingerprint())
            val snap = c.pull(0)
            if (snap.seq > since) since = snap.seq
            applyRemoteItems(snap.items.orEmpty())
            val books = collectBooksToPush(snap.items.orEmpty())
            pushBooks(c, books)
            try {
                devices = c.status().devices.orEmpty()
            } catch (_: Exception) {
            }
            touch()
            if (loopJob?.isActive == true) setStatus(buildConnectedStatus(), true)
            "同步完成：上传 ${books.size} 本，服务器版本 ${snap.seq}"
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            "同步失败：${e.message}"
        }
    }

    /** 测试连接：成功返回说明文本，失败抛出异常由调用方展示。 */
    suspend fun testConnection(url: String, token: String, fingerprint: String): String = withContext(Dispatchers.IO) {
        if (token.isBlank()) throw IllegalStateException("请先填写同步密钥")
        val c = ProgressSyncClient(url, token, fingerprint)
        val health = c.health()
        if (!health.ok) throw IllegalStateException("服务器健康检查未通过")
        val st = c.status()
        "连接成功：${health.name} ${health.version} · 服务器已存 ${st.books} 本进度 · ${st.devices?.size ?: 0} 台设备"
    }

    fun logError(message: String, e: Throwable) {
        try {
            AppLog.put(message, e)
        } catch (_: Exception) {
        }
    }
}
