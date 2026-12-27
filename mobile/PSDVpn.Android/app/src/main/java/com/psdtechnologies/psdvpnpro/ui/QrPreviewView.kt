package com.psdtechnologies.psdvpnpro.ui

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.view.View
import com.psdtechnologies.psdvpnpro.data.QrCodeMatrix

/** Lightweight Canvas view rendering a crisp 2D QR profile matrix. */
class QrPreviewView(context: Context, text: String) : View(context) {
    private val matrix = QrCodeMatrix.encodeText(text)
    private val darkPaint = Paint().apply {
        color = Color.BLACK
        style = Paint.Style.FILL
    }
    private val bgPaint = Paint().apply {
        color = Color.WHITE
        style = Paint.Style.FILL
    }

    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        val sizePx = (180 * resources.displayMetrics.density).toInt()
        setMeasuredDimension(sizePx, sizePx)
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        canvas.drawRect(0f, 0f, width.toFloat(), height.toFloat(), bgPaint)
        val n = matrix.size
        if (n <= 0) return
        val pad = width * 0.05f
        val cell = (width - 2f * pad) / n
        for (r in 0 until n) {
            for (c in 0 until n) {
                if (!matrix[r][c]) continue
                val left = pad + c * cell
                val top = pad + r * cell
                canvas.drawRect(left, top, left + cell, top + cell, darkPaint)
            }
        }
    }
}
