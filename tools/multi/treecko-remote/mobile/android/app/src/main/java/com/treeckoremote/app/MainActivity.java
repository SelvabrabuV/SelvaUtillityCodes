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
import android.os.SystemClock;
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

import androidx.webkit.ProxyConfig;
import androidx.webkit.ProxyController;
import androidx.webkit.WebViewFeature;

import com.google.mlkit.vision.barcode.common.Barcode;
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions;
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning;

import java.security.cert.X509Certificate;
import java.util.Locale;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Android app for Treecko Remote.
 *
 * The phone UI is the same web app the Windows agent serves (pairing, viewer, keyboard, AI);
 * this activity shows it full screen in a WebView.
 *
 * Same Wi-Fi: the PC is identified by its own certificate's SHA-256 fingerprint, taken from the
 * QR code on the PC or confirmed by comparing the security code. The WebView always opens the PC
 * under a fixed name served through {@link LocalProxy}, so the origin (and the device key the web
 * app keeps for it) stays the same when the PC's IP address changes, for example when it moves
 * between the router's 2.4 GHz and 5 GHz networks. When the address stops answering,
 * {@link PcFinder} looks for the certificate on the local network and the connection continues.
 *
 * Tailscale addresses (https://…ts.net) have normal certificates and are opened directly.
 */
public class MainActivity extends Activity {
    private static final String PREFS = "treecko-remote";
    private static final String KEY_MODE = "mode";        // "lan" or "direct"
    private static final String KEY_DIRECT_URL = "direct.url";
    private static final String LEGACY_URL = "pcUrl";      // version 0.2
    private static final String LEGACY_PIN = "pin:";       // version 0.2
    /** Port the agent uses for same-Wi-Fi HTTPS (LocalNetwork.DefaultPort on the PC). */
    static final int LAN_PORT = 47801;
    private static final int BG = 0xFF0F1115;
    private static final int FG = 0xFFE6E8EE;
    private static final int MUTED = 0xFF9AA0AA;
    private static final int ACCENT = 0xFF3FB950;
    private static final int ERROR = 0xFFF85149;

    private final ExecutorService io = Executors.newCachedThreadPool();
    private FrameLayout root;
    private WebView web;
    private View overlay;
    private String origin;
    private LanPc lan;
    private LocalProxy proxy;
    private final Object findGate = new Object();
    private long lastFindAt;
    private String lastFindResult;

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

        migrateLegacyPrefs();
        if (handleConnectLink(getIntent())) return;
        openSaved();
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        handleConnectLink(intent);
    }

    private void openSaved() {
        LanPc saved = LanPc.load(prefs());
        String direct = prefs().getString(KEY_DIRECT_URL, null);
        if ("lan".equals(prefs().getString(KEY_MODE, null)) && saved != null) openLan(saved);
        else if (direct != null) openDirect(direct);
        else showSetup(null);
    }

    /** Version 0.2 saved "https://<ip>:47801/" with a pin per address; keep that PC. */
    private void migrateLegacyPrefs() {
        SharedPreferences p = prefs();
        String url = p.getString(LEGACY_URL, null);
        if (url == null || p.contains(KEY_MODE)) return;
        Uri u = Uri.parse(url);
        String pin = p.getString(LEGACY_PIN + originOf(u), null);
        SharedPreferences.Editor e = p.edit().remove(LEGACY_URL);
        for (String k : p.getAll().keySet()) if (k.startsWith(LEGACY_PIN)) e.remove(k);
        if (pin != null && u.getHost() != null) {
            LanPc.fromUrl(url, pin, null).save(e);
            e.putString(KEY_MODE, "lan");
        } else {
            e.putString(KEY_DIRECT_URL, url).putString(KEY_MODE, "direct");
        }
        e.apply();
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
        LanPc saved = LanPc.load(prefs());
        if (saved != null) input.setText(saved.host + ":" + saved.port);
        else if (prefs().getString(KEY_DIRECT_URL, null) != null) input.setText(prefs().getString(KEY_DIRECT_URL, ""));
        box.addView(input, matchWidth());
        box.addView(space(8));

        Button connect = button("Connect", false);
        Runnable go = () -> connectTyped(input.getText().toString(), err);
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

    private void showBusy(String message) {
        LinearLayout box = column();
        box.setGravity(Gravity.CENTER);
        box.setBackgroundColor(BG);
        box.addView(text(message, 17, FG, false));
        showOverlay(box);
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
        // The QR code came from the PC's own screen, so it is trusted as is.
        LanPc pc = LanPc.fromUrl(url, fp, link.getQueryParameter("name"));
        saveLan(pc);
        openLan(pc);
        return true;
    }

    /** A typed address: a local one is checked by certificate first; a Tailscale one opens directly. */
    private void connectTyped(String raw, TextView err) {
        String url = normalize(raw);
        if (url == null) {
            err.setText("Type the address from the PC, for example 192.168.1.5:" + LAN_PORT
                    + " or https://my-pc.tail1234.ts.net");
            err.setVisibility(View.VISIBLE);
            return;
        }
        Uri u = Uri.parse(url);
        if (!"https".equals(u.getScheme()) || !isLocalHost(u.getHost())) {
            prefs().edit().putString(KEY_DIRECT_URL, url).putString(KEY_MODE, "direct").apply();
            openDirect(url);
            return;
        }
        String host = u.getHost();
        int port = u.getPort() > 0 ? u.getPort() : LAN_PORT;
        showBusy("Checking " + host + " …");
        io.execute(() -> {
            String fp = PcFinder.probeFingerprint(host, port, 4000);
            runOnUiThread(() -> {
                if (isFinishing()) return;
                if (fp == null) {
                    showSetup("Could not reach " + host + ":" + port + ". Check that the phone is on the same "
                            + "Wi-Fi and that Treecko Remote runs on the PC.");
                    return;
                }
                LanPc known = LanPc.load(prefs());
                if (known != null && known.fingerprint.equals(fp)) {
                    known.host = host;
                    saveLan(known);
                    openLan(known);
                    return;
                }
                new AlertDialog.Builder(this)
                        .setTitle("Is this your PC?")
                        .setMessage("Check that this security code matches the one in the PC's "
                                + "\"Connect a phone (same Wi-Fi)\" window:\n\n" + securityCode(fp)
                                + "\n\nOnly continue if they are the same.")
                        .setCancelable(false)
                        .setPositiveButton("Codes match", (d, w) -> {
                            LanPc pc = new LanPc(fp, host, port, null);
                            saveLan(pc);
                            openLan(pc);
                        })
                        .setNegativeButton("Cancel", (d, w) -> showSetup("Not connected. Scan the QR code on the PC to connect safely."))
                        .show();
            });
        });
    }

    private void saveLan(LanPc pc) {
        SharedPreferences.Editor e = prefs().edit();
        pc.save(e);
        e.putString(KEY_MODE, "lan").remove(KEY_DIRECT_URL).apply();
    }

    /** IP addresses and names that only make sense on the home network. */
    static boolean isLocalHost(String host) {
        if (host == null) return false;
        String h = host.toLowerCase(Locale.ROOT);
        return h.matches("\\d{1,3}(\\.\\d{1,3}){3}") || h.endsWith(".local") || h.endsWith(".lan")
                || h.endsWith(".home") || h.endsWith(".home.arpa") || !h.contains(".");
    }

    /**
     * Accepts "192.168.1.5", "192.168.1.5:47801", "my-pc.tail1234.ts.net", or a full URL and returns
     * "https://host[:port]/", or null. A local address without a port gets the same-Wi-Fi port.
     */
    static String normalize(String raw) {
        String s = raw == null ? "" : raw.trim();
        if (s.isEmpty()) return null;
        if (!s.contains("://")) s = "https://" + s;
        Uri u = Uri.parse(s);
        String scheme = u.getScheme() == null ? "" : u.getScheme().toLowerCase(Locale.ROOT);
        String host = u.getHost() == null ? "" : u.getHost().toLowerCase(Locale.ROOT);
        if (host.isEmpty()) return null;
        boolean loopback = host.equals("localhost") || host.equals("127.0.0.1");
        // The web app needs a secure context (WebCrypto keys): HTTPS, or localhost for development.
        if (!scheme.equals("https") && !(scheme.equals("http") && loopback)) return null;
        int port = u.getPort();
        if (port <= 0 && scheme.equals("https") && isLocalHost(host) && !loopback) port = LAN_PORT;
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

    /** Same Wi-Fi: open the PC under its fixed name through the in-app tunnel. */
    private void openLan(LanPc pc) {
        if (showUpdateWebViewIfNeeded()) return;
        lan = pc;
        if (!WebViewFeature.isFeatureSupported(WebViewFeature.PROXY_OVERRIDE)) {
            // Very old WebView: fall back to the address itself (pairing is then tied to it).
            load(pc.directUrl());
            return;
        }
        try {
            if (proxy == null || !proxy.stableHost().equals(pc.stableHost())) {
                if (proxy != null) proxy.close();
                proxy = new LocalProxy(pc.stableHost(), new LocalProxy.Resolver() {
                    @Override
                    public String currentHost() {
                        return lan == null ? null : lan.host;
                    }

                    @Override
                    public String rediscover() {
                        return rediscoverPc();
                    }
                });
            }
        } catch (Exception e) {
            load(pc.directUrl());
            return;
        }
        ProxyConfig config = new ProxyConfig.Builder().addProxyRule("127.0.0.1:" + proxy.port()).build();
        ProxyController.getInstance().setProxyOverride(config, Runnable::run, () -> load(pc.stableUrl()));
    }

    /** Tailscale (or development) address with a normal certificate: no tunnel, no pin. */
    private void openDirect(String url) {
        if (showUpdateWebViewIfNeeded()) return;
        lan = null;
        if (proxy != null) {
            proxy.close();
            proxy = null;
        }
        if (WebViewFeature.isFeatureSupported(WebViewFeature.PROXY_OVERRIDE)) {
            ProxyController.getInstance().clearProxyOverride(Runnable::run, () -> load(url));
        } else {
            load(url);
        }
    }

    /**
     * Called by the tunnel when the PC's last address does not answer. Several connections can
     * fail at once; they share one search, and a fresh result is reused for a few seconds.
     */
    private String rediscoverPc() {
        LanPc pc = lan;
        if (pc == null) return null;
        synchronized (findGate) {
            if (SystemClock.elapsedRealtime() - lastFindAt < 5000) return lastFindResult;
            String found = PcFinder.find(getApplicationContext(), pc.fingerprint, pc.port, pc.host);
            lastFindAt = SystemClock.elapsedRealtime();
            lastFindResult = found;
            if (found != null && !found.equals(pc.host)) {
                pc.host = found;
                SharedPreferences.Editor e = prefs().edit();
                pc.save(e);
                e.apply();
            }
            return found;
        }
    }

    @SuppressLint("SetJavaScriptEnabled")
    private void load(String url) {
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
            return x == null ? null : PcFinder.fingerprint(x.getEncoded());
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
            if (request.isForMainFrame()) {
                showError(lan != null
                        ? "The PC did not answer on this Wi-Fi, and the app could not find it at another address."
                        : "Cannot reach the PC (" + error.getDescription() + ").");
            }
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
            // Same Wi-Fi: only the PC's own pinned certificate is accepted. Everything else is refused.
            LanPc pc = lan;
            String host = Uri.parse(error.getUrl()).getHost();
            String fp = fingerprint(error.getCertificate());
            boolean ourPc = pc != null && host != null
                    && (host.equalsIgnoreCase(pc.stableHost()) || host.equalsIgnoreCase(pc.host));
            if (ourPc && pc.fingerprint.equals(fp)) {
                handler.proceed();
                return;
            }
            handler.cancel();
            if (ourPc) {
                showError("The PC's security certificate has changed, so the app did not connect. "
                        + "If you reinstalled Treecko Remote on the PC, scan its QR code again. "
                        + "Otherwise someone may be intercepting the connection.");
            } else if (sameOrigin(Uri.parse(error.getUrl()))) {
                showError("The PC's HTTPS certificate is not valid.");
            }
        }

        @Override
        public boolean onRenderProcessGone(WebView view, RenderProcessGoneDetail detail) {
            // Recover instead of crashing the app; the web app reconnects on load.
            root.removeView(web);
            web.destroy();
            web = null;
            openSaved();
            return true;
        }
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
            synchronized (findGate) {
                lastFindAt = 0; // search again
            }
            if (web != null) web.reload();
            else openSaved();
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
        if (web != null) {
            root.removeView(web);
            web.destroy();
            web = null;
        }
        if (proxy != null) proxy.close();
        io.shutdownNow();
        super.onDestroy();
    }

    // ---- Small view helpers.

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
