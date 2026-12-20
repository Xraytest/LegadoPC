package io.legado.app.help.sync

/**
 * legado-sync 服务端 JSON 模型（与 PC 端 LegadoPC.Core.Sync 及服务端字段一致）。
 * chapterPos 为章内千分比 0..1000。
 */
data class SyncProgressItem(
    var key: String = "",
    var name: String = "",
    var author: String = "",
    var bookUrl: String = "",
    var chapterIndex: Int = 0,
    var chapterTitle: String = "",
    var chapterPos: Int = 0,
    var chapterTime: Long = 0L,
    var totalChapters: Int = 0,
    var deviceId: String = "",
    var deviceName: String = "",
    var version: Long = 0L,
    var updatedAt: Long = 0L,
)

data class SyncPullResponse(
    val ok: Boolean = false,
    val seq: Long = 0L,
    val serverTime: Long = 0L,
    val reset: Boolean = false,
    val items: List<SyncProgressItem>? = null,
)

data class SyncPushResult(
    val key: String = "",
    val applied: Boolean = false,
    val record: SyncProgressItem? = null,
)

data class SyncPushResponse(
    val ok: Boolean = false,
    val seq: Long = 0L,
    val serverTime: Long = 0L,
    val changed: Boolean = false,
    val results: List<SyncPushResult>? = null,
)

data class SyncDeviceInfo(
    val id: String = "",
    val name: String = "",
    val platform: String = "",
    val lastSeen: Long = 0L,
    val lastVersion: Long = 0L,
)

data class SyncStatusResponse(
    val ok: Boolean = false,
    val name: String = "",
    val version: String = "",
    val time: Long = 0L,
    val seq: Long = 0L,
    val books: Int = 0,
    val devices: List<SyncDeviceInfo>? = null,
)

data class SyncHealthResponse(
    val ok: Boolean = false,
    val name: String = "",
    val version: String = "",
    val time: Long = 0L,
)

class SyncApiException(val statusCode: Int, val errorCode: String, message: String) : Exception(message)
