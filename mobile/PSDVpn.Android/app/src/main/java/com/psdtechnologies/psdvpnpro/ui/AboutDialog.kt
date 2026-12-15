package com.psdtechnologies.psdvpnpro.ui

import android.content.Context
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.psdtechnologies.psdvpnpro.R

object AboutDialog {
    fun show(context: Context) {
        MaterialAlertDialogBuilder(context)
            .setTitle(R.string.title_about)
            .setMessage(R.string.about_body)
            .setPositiveButton(android.R.string.ok, null)
            .show()
    }
}
