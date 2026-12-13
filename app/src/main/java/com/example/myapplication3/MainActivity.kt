package com.example.myapplication3

import android.net.Uri
import android.os.Bundle
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity

class MainActivity : AppCompatActivity() {
    private var pendingFile: ValueCallback<Array<Uri>>? = null
    private lateinit var browser: WebView
    private val picker = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        pendingFile?.onReceiveValue(WebChromeClient.FileChooserParams.parseResult(result.resultCode, result.data))
        pendingFile = null
    }
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val layout = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(16, 48, 16, 24) }
        val prefs = getPreferences(MODE_PRIVATE)
        val address = EditText(this).apply {
            setSingleLine(true)
            hint = "Адрес сервера приложения"
            setText(prefs.getString("server", "http://10.0.2.2:5080"))
            inputType = android.text.InputType.TYPE_CLASS_TEXT or android.text.InputType.TYPE_TEXT_VARIATION_URI
        }
        val connect = Button(this).apply { text = "Открыть приложение" }
        browser = WebView(this).apply {
            settings.javaScriptEnabled = true
            settings.domStorageEnabled = true
            settings.allowFileAccess = false
            settings.allowContentAccess = true
            webViewClient = WebViewClient()
            webChromeClient = object : WebChromeClient() {
                override fun onShowFileChooser(view: WebView?, callback: ValueCallback<Array<Uri>>, params: FileChooserParams): Boolean {
                    pendingFile?.onReceiveValue(null)
                    pendingFile = callback
                    return try { picker.launch(params.createIntent()); true } catch (_: Exception) {
                        pendingFile?.onReceiveValue(null); pendingFile = null; false
                    }
                }
            }
        }
        connect.setOnClickListener {
            val url = address.text.toString().trim()
            val uri = Uri.parse(url)
            if (uri.scheme !in listOf("http", "https") || uri.host.isNullOrBlank()) {
                address.error = "Введите http://адрес:порт"
            } else {
                prefs.edit().putString("server", url).apply()
                browser.loadUrl(url)
            }
        }
        layout.addView(address)
        layout.addView(connect)
        layout.addView(browser, LinearLayout.LayoutParams(-1, 0, 1f))
        setContentView(layout)
        connect.performClick()
    }
    override fun onDestroy() {
        pendingFile?.onReceiveValue(null)
        browser.destroy()
        super.onDestroy()
    }
}
