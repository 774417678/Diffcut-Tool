package io.diffcut.mobile;

import android.webkit.ValueCallback;

interface GameScript {
    void evaluateJavascript(String script, ValueCallback<String> callback);
}
