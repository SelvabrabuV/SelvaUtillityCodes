package com.treeckoremote.app;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageInfo;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Insets;
import android.graphics.Typeface;
import android.net.Uri;
import android.net.http.SslCertificate;
import android.net.http.SslError;
import android.os.Build;
import android.os.Bundle;
import android.text.InputType;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsets;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.webkit.PermissionRequest;
import android.webkit.RenderProcessGoneDetail;
import android.webkit.SslErrorHandler;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.window.OnBackInvokedDispatcher;

import com.google.mlkit.vision.barcode.common.Barcode;
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions;
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning;

import java.security.MessageDigest;
import java.security.cert.X509Certificate;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * Android app for Treecko Remote.
 *
 * The phone UI is the same web app the Windows agent serves (pairing, viewer, keyboard, AI);
 * this activity shows it full screen in a WebView.
 *
 * Same Wi-Fi: the agent serves HTTPS with its own self-signed certificate. The app pins that
 * certificate's SHA-256 fingerprint, either from the QR code shown on the PC or after the person
 * confirms that the security code matches the one on the PC. Any other certificate is refused.
 * Tailscale addresses (https://…ts.net) have normal certificates and need no pin.
 *
 * Device keys stay in the WebView's IndexedDB as non-extractable WebCrypto keys, exactly as in a
 * browser. Navigation is locked to the PC's origin; other links open in the browser.
 */
public class MainActivity extends Activity {
    private static final String PREFS = "treecko-remote";
    private static final String KEY_URL = "pcUrl";
    private static final String PIN_PREFIX = "pin:";
    /** Port the agent uses for same-Wi-Fi HTTPS (LocalNetwork.DefaultPort on the PC). */
    static final int LAN_PORT = 47801;
    private static final int BG = 0xFF0F1115;
    private static final int FG = 0xFFE6E8EE;
    private static final int MUTED = 0xFF9AA0AA;
    private static final int ACCENT = 0xFF3FB950;
    private static final int ERROR = 0xFFF85149;

    private FrameLayout root;
    private WebView web;
    private View overlay;
    private String origin;
    private AlertDialog trustDialog;
    private final List<SslErrorHandler> pendingTrust = new ArrayList<>();

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);

        root = new FrameLayout(this);
        root.setBackgroundColor(BG);
        setContentView(root);
        applyInsets();

        if (BuildConfig.DEBUG) WebView.setWebContentsDebuggingEnabled(true);

        if (Build.VERSION.SDK_INT >= 33) {
            getOnBackInvokedDispatcher().registerOnBackInvokedCallback(
                    OnBackInvokedDispatcher.PRIORITY_DEFAULT, this::handleBack);
        }

        if (handleConnectLink(getIntent())) return;
        String saved = prefs().getString(KEY_URL, null);
        if (saved != null) openPc(saved);
        else showSetup(null);
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        handleConnectLink(intent);
    }

    // ---- Layout: draw edge to edge and pad for the status bar, navigation bar, cutout, and keyboard.

    private void applyInsets() {
        if (Build.VERSION.SDK_INT < 30) return; // older Android resizes the window for us (adjustResize)
        getWindow().setDecorFitsSystemWindows(false);
        root.setOnApplyWindowInsetsListener((v, insets) -> {
            Insets i = insets.getInsets(WindowInsets.Type.systemBars()
                    | WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
            v.setPadding(i.left, i.top, i.right, i.bottom);
            return WindowInsets.CONSUMED;
        });
    }

    // ---- First run and "Change PC".

    private void showSetup(String error) {
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(BG);
        scroll.setFillViewport(true);
        LinearLayout box = column();
        box.setGravity(Gravity.CENTER_VERTICAL);
        scroll.addView(box);

        box.addView(text("Treecko Remote", 26, FG, true));
        box.addView(space(8));
        box.addView(text("Connect the phone to the same Wi-Fi as your PC. On the PC, double-click the "
                + "Treecko Remote icon next to the clock to show the QR code.", 15, MUTED, false));
        box.addView(space(16));

        TextView err = text(error == null ? "" : error, 14, ERROR, false);
        err.setVisibility(error == null ? View.GONE : View.VISIBLE);

        Button scan = button("Scan QR code", true);
        scan.setOnClickListener(v -> scanQr(err));
        box.addView(scan, matchWidth());
        box.addView(err);

        box.addView(space(24));
        box.addView(text("Or type the address shown on the PC", 14, MUTED, false));
        EditText input = new EditText(this);
        input.setSingleLine(true);
        input.setHint("192.168.1.5:" + LAN_PORT);
        input.setHintTextColor(0xFF5C626C);
        input.setTextColor(FG);
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        input.setImeOptions(EditorInfo.IME_ACTION_GO);
        String saved = prefs().getString(KEY_URL, null);
        if (saved != null) input.setText(saved);
        box.addView(input, matchWidth());
        box.addView(space(8));

        Button connect = button("Connect", false);
        Runnable go = () -> {
            String url = normalize(input.getText().toString());
            if (url == null) {
                err.setText("Type the address from the PC, for example 192.168.1.5:" + LAN_PORT
                        + " or https://my-pc.tail1234.ts.net");
                err.setVisibility(View.VISIBLE);
                return;
            }
            prefs().edit().putString(KEY_URL, url).apply();
            openPc(url);
        };
        connect.setOnClickListener(v -> go.run());
        input.setOnEditorActionListener((v, actionId, event) -> {
            if (actionId == EditorInfo.IME_ACTION_GO
                    || (event != null && event.getKeyCode() == KeyEvent.KEYCODE_ENTER)) {
                go.run();
                return true;
            }
            return false;
        });
        box.addView(connect, matchWidth());

        if (web != null) {
            box.addView(space(8));
            Button cancel = button("Cancel", false);
            cancel.setOnClickListener(v -> hideOverlay());
            box.addView(cancel, matchWidth());
        }

        box.addView(space(24));
        box.addView(text("Away from home? Use your PC's Tailscale address (https://…ts.net) instead.", 13, MUTED, false));

        showOverlay(scroll);
    }

    private void scanQr(TextView err) {
        GmsBarcodeScannerOptions options = new GmsBarcodeScannerOptions.Builder()
                .setBarcodeFormats(Barcode.FORMAT_QR_CODE)
                .build();
        GmsBarcodeScanning.getClient(this, options).startScan()
                .addOnSuccessListener(code -> {
                    String raw = code.getRawValue();
                    if (raw == null || !handleConnectLink(Uri.parse(raw))) {
                        err.setText("That is not a Treecko Remote code. Scan the code in the PC's "
                                + "\"Connect a phone (same Wi-Fi)\" window.");
                        err.setVisibility(View.VISIBLE);
                    }
                })
                .addOnFailureListener(e -> {
                    err.setText("The QR scanner is not available on this phone. Type the address instead.");
                    err.setVisibility(View.VISIBLE);
                });
    }

    private boolean handleConnectLink(Intent intent) {
        if (intent == null || !Intent.ACTION_VIEW.equals(intent.getAction()) || intent.getData() == null) return false;
        boolean ok = handleConnectLink(intent.getData());
        if (!ok) showSetup("That link is not a valid Treecko Remote code.");
        return true;
    }

    /** treecko://connect?url=https://192.168.1.5:47801&fp=<64 hex>&name=<PC name>, from the PC's QR code. */
    private boolean handleConnectLink(Uri link) {
        if (!"treecko".equalsIgnoreCase(link.getScheme()) || !"connect".equalsIgnoreCase(link.getHost())) return false;
        String url = normalize(link.getQueryParameter("url"));
        String fp = link.getQueryParameter("fp");
        if (url == null || fp == null || !fp.matches("[0-9a-f]{64}")) return false;
        // The QR code came from the PC's own screen, so its fingerprint replaces any earlier pin.
        prefs().edit().putString(KEY_URL, url).putString(PIN_PREFIX + originOf(Uri.parse(url)), fp).apply();
        openPc(url);
        return true;
    }

    /**
     * Accepts "192.168.1.5", "192.168.1.5:47801", "my-pc.tail1234.ts.net", or a full URL and returns
     * "https://host[:port]/", or null. An IP address without a port gets the same-Wi-Fi port.
     */
    static String normalize(String raw) {
        String s = raw == null ? "" : raw.trim();
        if (s.isEmpty()) return null;
        if (!s.contains("://")) s = "https://" + s;
        Uri u = Uri.parse(s);
        String scheme = u.getScheme() == null ? "" : u.getScheme().toLowerCase(Locale.ROOT);
        String host = u.getHost() == null ? "" : u.getHost().toLowerCase(Locale.ROOT);
        if (host.isEmpty()) return null;
        boolean local = host.equals("localhost") || host.equals("127.0.0.1");
        // The web app needs a secure context (WebCrypto keys): HTTPS, or localhost for development.
        if (!scheme.equals("https") && !(scheme.equals("http") && local)) return null;
        int port = u.getPort();
        if (port <= 0 && scheme.equals("https") && host.matches("\\d{1,3}(\\.\\d{1,3}){3}")) port = LAN_PORT;
        return scheme + "://" + host + (port > 0 ? ":" + port : "") + "/";
    }

    // ---- The remote-control page.

    /** Major version of the installed Android System WebView, or -1 if unknown. */
    private static int webViewMajor() {
        PackageInfo p = WebView.getCurrentWebViewPackage();
        if (p == null || p.versionName == null) return -1;
        try {
            return Integer.parseInt(p.versionName.split("\\.")[0]);
        } catch (NumberFormatException e) {
            return -1;
        }
    }

    /** The web app is built for ES2022 and uses WebCodecs, which need Chromium 94 or newer. */
    private boolean showUpdateWebViewIfNeeded() {
        int major = webViewMajor();
        int min = BuildConfig.MIN_WEBVIEW_MAJOR;
        if (major < 0 || major >= min) return false;
        LinearLayout box = column();
        box.setGravity(Gravity.CENTER);
        box.setBackgroundColor(BG);
        box.addView(text("Update Android System WebView", 22, FG, true));
        box.addView(space(8));
        box.addView(text("This phone's WebView is version " + major + ". Treecko Remote needs version "
                + min + " or newer. Update \"Android System WebView\" and Chrome in the "
                + "Play Store, then open the app again.", 15, MUTED, false));
        box.addView(space(20));
        Button store = button("Open Play Store", true);
        store.setOnClickListener(v -> {
            try {
                startActivity(new Intent(Intent.ACTION_VIEW,
                        Uri.parse("market://details?id=com.google.android.webview")));
            } catch (Exception e) {
                startActivity(new Intent(Intent.ACTION_VIEW,
                        Uri.parse("https://play.google.com/store/apps/details?id=com.google.android.webview")));
            }
        });
        box.addView(store, matchWidth());
        showOverlay(box);
        return true;
    }

    @SuppressLint("SetJavaScriptEnabled")
    private void openPc(String url) {
        if (showUpdateWebViewIfNeeded()) return;
        hideOverlay();
        origin = originOf(Uri.parse(url));
        if (web == null) {
            web = new WebView(this);
            web.setBackgroundColor(BG);
            WebSettings s = web.getSettings();
            s.setJavaScriptEnabled(true);
            s.setDomStorageEnabled(true);
            s.setMediaPlaybackRequiresUserGesture(false);
            s.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
            s.setAllowFileAccess(false);
            s.setAllowContentAccess(false);
            s.setSupportZoom(false); // the app has its own pinch-zoom on the remote screen
            s.setBuiltInZoomControls(false);
            s.setTextZoom(100);
            s.setUserAgentString(s.getUserAgentString() + " TreeckoRemoteAndroid/" + BuildConfig.VERSION_NAME);
            web.setWebViewClient(new Client());
            web.setWebChromeClient(new WebChromeClient() {
                @Override
                public void onPermissionRequest(PermissionRequest request) {
                    request.deny(); // the app only receives video; it never needs the camera or microphone
                }
            });
            root.addView(web, 0, new FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        }
        web.loadUrl(url);
    }

    static String originOf(Uri u) {
        return (u.getScheme() + "://" + u.getAuthority()).toLowerCase(Locale.ROOT);
    }

    private boolean sameOrigin(Uri u) {
        return origin != null && origin.equals(originOf(u));
    }

    /** Lowercase hex SHA-256 of the certificate (same as the fingerprint the PC shows). */
    static String fingerprint(SslCertificate cert) {
        if (cert == null) return null;
        try {
            X509Certificate x = cert.getX509Certificate();
            if (x == null) return null;
            byte[] d = MessageDigest.getInstance("SHA-256").digest(x.getEncoded());
            StringBuilder sb = new StringBuilder(64);
            for (byte b : d) sb.append(String.format(Locale.ROOT, "%02x", b));
            return sb.toString();
        } catch (Exception e) {
            return null;
        }
    }

    /** "3F2A-91C0-7D4E-B815": the first 64 bits, as the PC shows it. */
    static String securityCode(String fp) {
        String h = fp.toUpperCase(Locale.ROOT);
        return h.substring(0, 4) + "-" + h.substring(4, 8) + "-" + h.substring(8, 12) + "-" + h.substring(12, 16);
    }

    private final class Client extends WebViewClient {
        @Override
        public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
            Uri u = request.getUrl();
            if (sameOrigin(u)) return false;
            try {
                startActivity(new Intent(Intent.ACTION_VIEW, u));
            } catch (Exception ignored) {
                // no app can open it
            }
            return true;
        }

        @Override
        public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
            if (request.isForMainFrame()) showError("Cannot reach the PC (" + error.getDescription() + ").");
        }

        @Override
        public void onReceivedHttpError(WebView view, WebResourceRequest request, WebResourceResponse response) {
            if (request.isForMainFrame() && response.getStatusCode() >= 500) {
                showError("The PC answered with error " + response.getStatusCode()
                        + ". Is the Treecko Remote agent running?");
            }
        }

        @SuppressLint("WebViewClientOnReceivedSslError")
        @Override
        public void onReceivedSslError(WebView view, SslErrorHandler handler, SslError error) {
            // Only the PC's own pinned certificate is accepted; everything else is refused.
            Uri u = Uri.parse(error.getUrl());
            String o = originOf(u);
            String fp = fingerprint(error.getCertificate());
            String pin = prefs().getString(PIN_PREFIX + o, null);
            if (fp != null && fp.equals(pin)) {
                handler.proceed();
            } else if (pin != null) {
                handler.cancel();
                showError("The PC's security certificate has changed, so the app did not connect. "
                        + "If you reinstalled Treecko Remote on the PC, scan its QR code again. "
                        + "Otherwise someone may be intercepting the connection.");
            } else if (fp != null && o.equals(origin)) {
                askToTrust(fp, handler);
            } else {
                handler.cancel();
                if (o.equals(origin)) showError("The PC's HTTPS certificate is not valid.");
            }
        }

        @Override
        public boolean onRenderProcessGone(WebView view, RenderProcessGoneDetail detail) {
            // Recover instead of crashing the app; the web app reconnects on load.
            root.removeView(web);
            web.destroy();
            web = null;
            String saved = prefs().getString(KEY_URL, null);
            if (saved != null) openPc(saved);
            else showSetup(null);
            return true;
        }
    }

    /** First connection to a typed address: compare the security code with the PC before trusting it. */
    private void askToTrust(String fp, SslErrorHandler handler) {
        pendingTrust.add(handler);
        if (trustDialog != null && trustDialog.isShowing()) return;
        String pinOrigin = origin;
        trustDialog = new AlertDialog.Builder(this)
                .setTitle("Is this your PC?")
                .setMessage("Check that this security code matches the one in the PC's "
                        + "\"Connect a phone (same Wi-Fi)\" window:\n\n" + securityCode(fp)
                        + "\n\nOnly continue if they are the same.")
                .setCancelable(false)
                .setPositiveButton("Codes match", (d, w) -> {
                    prefs().edit().putString(PIN_PREFIX + pinOrigin, fp).apply();
                    for (SslErrorHandler h : pendingTrust) h.proceed();
                    pendingTrust.clear();
                })
                .setNegativeButton("Cancel", (d, w) -> {
                    for (SslErrorHandler h : pendingTrust) h.cancel();
                    pendingTrust.clear();
                    showSetup("Not connected. Scan the QR code on the PC to connect safely.");
                })
                .show();
    }

    private void showError(String message) {
        LinearLayout box = column();
        box.setGravity(Gravity.CENTER);
        box.setBackgroundColor(BG);
        box.addView(text("Cannot connect", 22, FG, true));
        box.addView(space(8));
        box.addView(text(message, 15, MUTED, false));
        box.addView(space(8));
        box.addView(text("Check that the phone is on the same Wi-Fi as the PC (or that Tailscale is on), "
                + "and that Treecko Remote is running on the PC (start.bat).", 14, MUTED, false));
        box.addView(space(20));
        Button retry = button("Retry", true);
        retry.setOnClickListener(v -> {
            hideOverlay();
            if (web != null) web.reload();
        });
        box.addView(retry, matchWidth());
        box.addView(space(8));
        Button change = button("Change PC", false);
        change.setOnClickListener(v -> showSetup(null));
        box.addView(change, matchWidth());
        showOverlay(box);
    }

    // ---- Back: leave the setup screen, go back in the page, or ask what to do.

    private void handleBack() {
        if (overlay != null && web != null) {
            hideOverlay();
        } else if (web != null && web.canGoBack()) {
            web.goBack();
        } else if (web != null) {
            new AlertDialog.Builder(this)
                    .setTitle("Treecko Remote")
                    .setItems(new CharSequence[]{"Change PC", "Exit"}, (d, which) -> {
                        if (which == 0) showSetup(null);
                        else finish();
                    })
                    .setNegativeButton("Cancel", null)
                    .show();
        } else {
            finish();
        }
    }

    @SuppressWarnings("deprecation")
    @Override
    public void onBackPressed() {
        handleBack(); // Android 12 and older; newer versions use the OnBackInvokedCallback
    }

    @Override
    protected void onPause() {
        super.onPause();
        if (web != null) web.onPause();
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (web != null) web.onResume();
    }

    @Override
    protected void onDestroy() {
        if (trustDialog != null) trustDialog.dismiss();
        if (web != null) {
            root.removeView(web);
            web.destroy();
            web = null;
        }
        super.onDestroy();
    }

    // ---- Small view helpers (no AndroidX needed).

    private SharedPreferences prefs() {
        return getSharedPreferences(PREFS, Context.MODE_PRIVATE);
    }

    private void showOverlay(View v) {
        hideOverlay();
        overlay = v;
        root.addView(v, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
    }

    private void hideOverlay() {
        if (overlay != null) {
            root.removeView(overlay);
            overlay = null;
        }
    }

    private int dp(int v) {
        return Math.round(TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, v, getResources().getDisplayMetrics()));
    }

    private LinearLayout column() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setPadding(dp(24), dp(24), dp(24), dp(24));
        return l;
    }

    private TextView text(String s, int sp, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(TypedValue.COMPLEX_UNIT_SP, sp);
        t.setTextColor(color);
        if (bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        return t;
    }

    private Button button(String label, boolean primary) {
        Button b = new Button(this);
        b.setText(label);
        b.setAllCaps(false);
        b.setTextColor(primary ? Color.BLACK : FG);
        b.setBackgroundTintList(ColorStateList.valueOf(primary ? ACCENT : 0xFF272B33));
        return b;
    }

    private View space(int heightDp) {
        View v = new View(this);
        v.setLayoutParams(new LinearLayout.LayoutParams(1, dp(heightDp)));
        return v;
    }

    private static LinearLayout.LayoutParams matchWidth() {
        return new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
    }
}
