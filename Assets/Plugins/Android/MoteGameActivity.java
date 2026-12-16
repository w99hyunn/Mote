package com.openframe.mote;

import android.os.Build;
import android.view.KeyEvent;
import android.view.View;
import android.window.OnBackInvokedCallback;
import android.window.OnBackInvokedDispatcher;
import androidx.core.graphics.Insets;
import androidx.core.view.ViewCompat;
import androidx.core.view.WindowInsetsCompat;
import com.unity3d.player.UnityPlayerGameActivity;

public final class MoteGameActivity extends UnityPlayerGameActivity {
    private static final java.util.concurrent.atomic.AtomicReference<String> pendingTap =
            new java.util.concurrent.atomic.AtomicReference<>();

    private static void captureTap(android.content.Intent intent) {
        if (intent == null || intent.getAction() == null ||
                !intent.getAction().startsWith("com.openframe.mote.PUSH.") ||
                (intent.getFlags() & android.content.Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY) != 0) return;
        String value = intent.getStringExtra("mote.tap");
        intent.removeExtra("mote.tap");
        if (value != null && value.length() < 1024) pendingTap.set(value);
    }

    @Override protected void onCreate(android.os.Bundle state) {
        if (state == null) captureTap(getIntent());
        super.onCreate(state);
    }

    @Override protected void onNewIntent(android.content.Intent intent) {
        captureTap(intent);
        super.onNewIntent(intent);
    }

    @androidx.annotation.Keep
    public static String takePushTap() { return pendingTap.getAndSet(null); }

    @androidx.annotation.Keep
    public boolean sharePlanetImage(String path, boolean story, String appId) {
        android.net.Uri uri = androidx.core.content.FileProvider.getUriForFile(
                this, getPackageName() + ".planetshare", new java.io.File(path));
        android.content.Intent intent = new android.content.Intent(story
                ? "com.instagram.share.ADD_TO_STORY" : android.content.Intent.ACTION_SEND);
        if (story) {
            intent.setPackage("com.instagram.android");
            intent.setDataAndType(uri, "image/png");
            intent.putExtra("source_application", appId);
            if (intent.resolveActivity(getPackageManager()) == null) return false;
        } else {
            intent.setType("image/png");
            intent.putExtra(android.content.Intent.EXTRA_STREAM, uri);
        }
        intent.setClipData(android.content.ClipData.newRawUri("Mote", uri));
        intent.addFlags(android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION);
        runOnUiThread(() -> {
            try {
                if (story) startActivityForResult(intent, 0);
                else startActivity(android.content.Intent.createChooser(intent, null));
            } catch (android.content.ActivityNotFoundException | SecurityException ex) {
                android.widget.Toast.makeText(this, "공유할 앱을 열 수 없어요.", android.widget.Toast.LENGTH_SHORT).show();
            }
        });
        return true;
    }

    @androidx.annotation.Keep
    public interface KeyboardListener { void changed(float fraction); }

    @androidx.annotation.Keep
    public interface BackListener { void pressed(); }

    private BackListener backListener;
    private OnBackInvokedCallback backCallback;

    @androidx.annotation.Keep
    public void setBackListener(BackListener listener) {
        runOnUiThread(() -> {
            backListener = listener;
            if (Build.VERSION.SDK_INT >= 33 && backCallback == null) {
                backCallback = this::onBackPressed;
                getOnBackInvokedDispatcher().registerOnBackInvokedCallback(
                        OnBackInvokedDispatcher.PRIORITY_DEFAULT, backCallback);
            }
        });
    }

    @Override
    public boolean dispatchKeyEvent(KeyEvent event) {
        if (backListener != null && event.getKeyCode() == KeyEvent.KEYCODE_BACK) {
            WindowInsetsCompat insets = ViewCompat.getRootWindowInsets(getWindow().getDecorView());
            if (insets == null || !insets.isVisible(WindowInsetsCompat.Type.ime())) {
                if (event.getAction() == KeyEvent.ACTION_UP && !event.isCanceled()) onBackPressed();
                return true;
            }
        }
        return super.dispatchKeyEvent(event);
    }

    @Override
    public void onBackPressed() {
        if (backListener != null) backListener.pressed();
        else super.onBackPressed();
    }

    @Override
    protected void onDestroy() {
        if (Build.VERSION.SDK_INT >= 33 && backCallback != null) {
            getOnBackInvokedDispatcher().unregisterOnBackInvokedCallback(backCallback);
        }
        backListener = null;
        super.onDestroy();
    }

    private KeyboardListener keyboardListener;
    private float keyboardOverlapFraction;

    @androidx.annotation.Keep
    public void setKeyboardListener(KeyboardListener listener) {
        runOnUiThread(() -> {
            keyboardListener = listener;
            listener.changed(keyboardOverlapFraction);
        });
    }

    private void updateKeyboardOverlap(float fraction) {
        if (fraction == keyboardOverlapFraction) return;
        keyboardOverlapFraction = fraction;
        if (keyboardListener != null) keyboardListener.changed(fraction);
    }

    @Override
    protected void onCreateSurfaceView() {
        super.onCreateSurfaceView();
        View content = findViewById(android.R.id.content);
        // Unity 6.6 uses visible insets as padding on the game surface.
        // Pass through keyboard and navigation insets, but draw under the status bar.
        ViewCompat.setOnApplyWindowInsetsListener(content, (view, insets) -> {
            WindowInsetsCompat applied = ViewCompat.onApplyWindowInsets(view, insets);
            return new WindowInsetsCompat.Builder(applied)
                    .setInsets(WindowInsetsCompat.Type.statusBars(), Insets.NONE)
                    .build();
        });
        // Compare the IME to the actual game surface. Some devices already resize it.
        View surface = mSurfaceView;
        int[] position = new int[2];
        android.graphics.Rect visible = new android.graphics.Rect();
        surface.getViewTreeObserver().addOnGlobalLayoutListener(() -> {
            View window = getWindow().getDecorView();
            WindowInsetsCompat insets = ViewCompat.getRootWindowInsets(window);
            if (insets == null || !insets.isVisible(WindowInsetsCompat.Type.ime()) || surface.getHeight() == 0) {
                updateKeyboardOverlap(0f);
                return;
            }
            window.getWindowVisibleDisplayFrame(visible);
            window.getLocationOnScreen(position);
            int keyboardTop = position[1] + window.getHeight() - insets.getInsets(WindowInsetsCompat.Type.ime()).bottom;
            if (!visible.isEmpty()) keyboardTop = Math.min(keyboardTop, visible.bottom);
            surface.getLocationOnScreen(position);
            float overlap = position[1] + surface.getHeight() - keyboardTop;
            updateKeyboardOverlap(Math.max(0f, Math.min(1f, overlap / surface.getHeight())));
        });
        ViewCompat.requestApplyInsets(content);
    }
}
