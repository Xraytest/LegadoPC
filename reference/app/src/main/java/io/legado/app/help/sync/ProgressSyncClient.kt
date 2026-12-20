package io.legado.app.help.sync

import io.legado.app.utils.GSON
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONObject
import java.net.URLEncoder
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLContext
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager

/**
 * legado-sync 服务的 HTTP 客户端：
 *  - Bearer 鉴权；
 *  - 可选证书 SHA-256 指纹钉扎（自签证书直连 IP 时使用，不依赖系统 CA）；
 *  - 长轮询 /events 实时接收其他设备的进度更新。
 */
class ProgressSyncClient(
    serverUrl: String,
    token: String,
    certFingerprint: String? = "",
) {
    val serverUrl: String = normalizeUrl(serverUrl)
    private val apiBase: String = "$serverUrl/legado-sync/v1"
    private val token: String = token.trim()
    private val http: OkHttpClient

    init {
        require(this.serverUrl.startsWith("http://", true) || this.serverUrl.startsWith("https://", true)) {
            "同步服务器地址必须以 http:// 或 https:// 开头"
        }
        val builder = OkHttpClient.Builder()
            .connectTimeout(10, TimeUnit.SECONDS)
            .readTimeout(45, TimeUnit.SECONDS)
            .writeTimeout(15, TimeUnit.SECONDS)
            .callTimeout(0, TimeUnit.SECONDS)
            .retryOnConnectionFailure(true)
        val fp = normalizeFingerprint(certFingerprint)
        if (fp.isNotEmpty()) {
            val trust = FingerprintTrustManager(fp)
            val sslContext = SSLContext.getInstance("TLS")
            sslContext.init(null, arrayOf<TrustManager>(trust), SecureRandom())
            builder.sslSocketFactory(sslContext.socketFactory, trust)
            // 指纹已固定到具体证书，服务器以公网 IP 直连，故不再校验主机名
            builder.hostnameVerifier { _, _ -> true }
        }
        http = builder.build()
    }

    fun health(): SyncHealthResponse =
        GSON.fromJson(exec("GET", "$serverUrl/health", auth = false), SyncHealthResponse::class.java)

    fun status(): SyncStatusResponse =
        GSON.fromJson(exec("GET", "$apiBase/status"), SyncStatusResponse::class.java)

    fun pull(since: Long): SyncPullResponse =
        GSON.fromJson(exec("GET", "$apiBase/progress?since=${since.coerceAtLeast(0)}"), SyncPullResponse::class.java)

    fun push(deviceId: String, deviceName: String, platform: String, items: List<SyncProgressItem>): SyncPushResponse {
        val root = JSONObject()
        root.put("deviceId", deviceId)
        root.put("deviceName", deviceName)
        root.put("platform", platform)
        val arr = org.json.JSONArray()
        for (item in items) {
            val o = JSONObject()
            o.put("name", item.name)
            o.put("author", item.author)
            o.put("bookUrl", item.bookUrl)
            o.put("chapterIndex", item.chapterIndex)
            o.put("chapterTitle", item.chapterTitle)
            o.put("chapterPos", item.chapterPos)
            o.put("chapterTime", item.chapterTime)
            o.put("totalChapters", item.totalChapters)
            arr.put(o)
        }
        root.put("items", arr)
        return GSON.fromJson(exec("POST", "$apiBase/progress", body = root.toString()), SyncPushResponse::class.java)
    }

    fun waitEvents(
        since: Long,
        deviceId: String,
        deviceName: String,
        platform: String,
        waitSeconds: Int = 25,
    ): SyncPullResponse {
        val wait = waitSeconds.coerceIn(0, 30)
        val q = "/events?since=${since.coerceAtLeast(0)}&wait=$wait" +
            "&deviceId=${URLEncoder.encode(deviceId, "UTF-8")}" +
            "&deviceName=${URLEncoder.encode(deviceName, "UTF-8")}" +
            "&platform=${URLEncoder.encode(platform, "UTF-8")}"
        return GSON.fromJson(exec("GET", apiBase + q), SyncPullResponse::class.java)
    }

    private fun exec(method: String, url: String, body: String? = null, auth: Boolean = true): String {
        val reqBuilder = Request.Builder().url(url).header("Accept", "application/json")
        if (auth && token.isNotEmpty()) reqBuilder.header("Authorization", "Bearer $token")
        if (method == "POST") {
            reqBuilder.post((body ?: "{}").toRequestBody("application/json; charset=utf-8".toMediaType()))
        } else {
            reqBuilder.get()
        }
        http.newCall(reqBuilder.build()).execute().use { resp ->
            val text = resp.body?.string().orEmpty()
            if (!resp.isSuccessful) {
                var code = ""
                var detail = ""
                try {
                    val obj = JSONObject(text)
                    code = obj.optString("error")
                    detail = obj.optString("detail")
                } catch (_: Exception) {
                }
                if (detail.isBlank()) detail = code
                val msg = when (resp.code) {
                    401 -> "同步密钥无效或缺失（401）"
                    else -> if (detail.isBlank()) "同步服务器返回 HTTP ${resp.code}" else detail
                }
                throw SyncApiException(resp.code, code, msg)
            }
            return text
        }
    }

    companion object {
        const val DEFAULT_SERVER_URL = "https://47.114.118.194:18500"
        const val DEFAULT_CERT_FINGERPRINT =
            "DD:04:F5:3B:AD:2E:21:A4:97:72:A3:FD:BB:CE:B6:00:D7:5C:B0:EF:60:73:48:E4:96:08:C7:D3:40:3A:28:89"

        fun normalizeUrl(url: String?): String = (url ?: "").trim().trimEnd('/')

        fun normalizeFingerprint(fp: String?): String {
            if (fp.isNullOrBlank()) return ""
            val sb = StringBuilder()
            for (ch in fp) {
                if (ch.isWhitespace() || ch == ':' || ch == '-') continue
                sb.append(ch.uppercaseChar())
            }
            return sb.toString()
        }

        fun fingerprintOf(cert: X509Certificate): String =
            MessageDigest.getInstance("SHA-256").digest(cert.encoded)
                .joinToString("") { "%02X".format(it) }
    }

    /** 仅信任 SHA-256 指纹与配置一致的服务器证书。 */
    private class FingerprintTrustManager(private val expected: String) : X509TrustManager {
        override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
            val leaf = chain?.firstOrNull() ?: throw CertificateException("服务器未提供证书")
            val actual = fingerprintOf(leaf)
            if (!actual.equals(expected, ignoreCase = true)) {
                throw CertificateException("服务器证书指纹不匹配")
            }
        }

        override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
            throw CertificateException("不支持客户端证书")
        }

        override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    }
}
