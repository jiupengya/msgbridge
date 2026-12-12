package com.msgbridge.core

import android.content.Context
import android.media.MediaScannerConnection
import android.util.Log
import java.io.File
import java.io.InputStream
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * 相册同步的接收端：把电脑推过来的 jpg 写进固定目录，保持和电脑文件夹同样的相对路径。
 *
 * 两个保护：
 *  - 先写 `.part` 再改名，断线不会留下半张打不开的图
 *  - 删掉的图挪进 `.trash/yyyyMMdd/`，不真删，后悔还能捞回来
 */
class PhotoSyncReceiver(private val context: Context) {

    companion object {
        private const val TAG = "MsgBridge/PhotoSync"

        /** 读写块先开大：64 KB 时系统调用次数太多，256 KB 明显快一些 */
        private const val BufferSize = 256 * 1024
    }

    private val root: File
        get() = File(Prefs.photoRoot)

    /** 本轮写成功的文件，等全部收完再一次性通知媒体库 */
    private val pendingScan = mutableListOf<String>()

    fun rootExists(): Boolean = root.exists() || root.mkdirs()

    /**
     * 收到一个文件。调用方保证 [input] 后面紧跟的正好是 [size] 字节内容，
     * 这里会恰好读走这么多，读不够就按失败处理。
     */
    fun receive(path: String, size: Long, mtime: Long, input: InputStream): Boolean {
        return try {
            val target = resolve(path)
            if (target == null) {
                Log.w(TAG, "路径非法：$path")
                return consumeAndFail(input, size)
            }

            target.parentFile?.mkdirs()
            val part = File(target.parentFile, target.name + ".part")

            var written = 0L
            part.outputStream().use { out ->
                val buf = ByteArray(BufferSize)
                while (written < size) {
                    val want = minOf(buf.size.toLong(), size - written).toInt()
                    val n = input.read(buf, 0, want)
                    if (n == -1) {
                        Log.w(TAG, "流提前结束：$path ($written/$size)")
                        part.delete()
                        return false
                    }
                    out.write(buf, 0, n)
                    written += n
                }
            }

            if (target.exists()) target.delete()
            if (!part.renameTo(target)) {
                Log.w(TAG, "改名失败：$path")
                return false
            }

            // 媒体库扫描很贵（要写数据库 + 生成缩略图），一张一扫会把写入拖慢，
            // 先攒着，等本轮结束再批量通知
            synchronized(pendingScan) { pendingScan.add(target.absolutePath) }
            Log.i(TAG, "收到 $path (${size} 字节)")
            true
        } catch (e: Exception) {
            Log.w(TAG, "接收 $path 失败：${e.message}")
            runCatching { consume(input, size) }
            false
        }
    }

    /**
     * 本轮收完，一次性把新文件告诉媒体库。
     * 一张一扫太贵，批量扫既快又不会和写入抢 IO。
     */
    fun flushMediaScan() {
        val paths = synchronized(pendingScan) {
            val copy = pendingScan.toList()
            pendingScan.clear()
            copy
        }
        if (paths.isEmpty()) return
        runCatching {
            MediaScannerConnection.scanFile(context, paths.toTypedArray(), null, null)
            Log.i(TAG, "媒体库扫描 ${paths.size} 个文件")
        }
    }

    /** 删除：不真删，挪进 .trash/yyyyMMdd/ 保留原相对路径。 */    fun delete(path: String): Boolean {
        return try {
            val target = resolve(path) ?: return false
            if (!target.exists()) return true

            val stamp = SimpleDateFormat("yyyyMMdd", Locale.US).format(Date())
            val trash = File(root, ".trash/$stamp/$path")
            trash.parentFile?.mkdirs()
            val ok = target.renameTo(trash)
            if (ok) Log.i(TAG, "移除 $path → .trash/$stamp")
            ok
        } catch (e: Exception) {
            Log.w(TAG, "删除 $path 失败：${e.message}")
            false
        }
    }

    /**
     * 防目录穿越：解析后的绝对路径必须仍在 root 里面，
     * 否则 `../../` 这种就能写到任意位置去。
     */
    private fun resolve(relPath: String): File? {
        return try {
            if (relPath.isBlank()) return null
            val base = root.canonicalFile
            val target = File(base, relPath).canonicalFile
            if (target.path == base.path) return null
            if (!target.path.startsWith(base.path + File.separator)) return null
            target
        } catch (e: Exception) {
            null
        }
    }

    private fun consume(input: InputStream, size: Long) {
        var remaining = size
        val buf = ByteArray(BufferSize)
        while (remaining > 0) {
            val n = input.read(buf, 0, minOf(buf.size.toLong(), remaining).toInt())
            if (n == -1) return
            remaining -= n
        }
    }

    /** 路径非法也得把字节读掉，否则后面的 JSON 行会错位 */
    private fun consumeAndFail(input: InputStream, size: Long): Boolean {
        runCatching { consume(input, size) }
        return false
    }
}
