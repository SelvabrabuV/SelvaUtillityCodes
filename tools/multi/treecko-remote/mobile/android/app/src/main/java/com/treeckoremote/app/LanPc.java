package com.treeckoremote.app;

import android.content.SharedPreferences;
import android.net.Uri;

/**
 * A PC on the same Wi-Fi, identified by its certificate fingerprint (not by its address).
 * {@link #host} is only where it was last seen; {@link PcFinder} updates it when it changes.
 */
final class LanPc {
    private static final String KEY_FP = "lan.fp";
    private static final String KEY_HOST = "lan.host";
    private static final String KEY_PORT = "lan.port";
    private static final String KEY_NAME = "lan.name";

    final String fingerprint;
    final int port;
    volatile String host;
    final String name;

    LanPc(String fingerprint, String host, int port, String name) {
        this.fingerprint = fingerprint;
        this.host = host;
        this.port = port;
        this.name = name;
    }

    /** A fixed name for this PC, so the WebView origin (and the pairing stored for it) never changes. */
    String stableHost() {
        return "pc-" + fingerprint.substring(0, 12) + ".treecko.home.arpa";
    }

    String stableUrl() {
        return "https://" + stableHost() + ":" + port + "/";
    }

    String directUrl() {
        return "https://" + host + ":" + port + "/";
    }

    void save(SharedPreferences.Editor e) {
        e.putString(KEY_FP, fingerprint).putString(KEY_HOST, host).putInt(KEY_PORT, port).putString(KEY_NAME, name);
    }

    static void clear(SharedPreferences.Editor e) {
        e.remove(KEY_FP).remove(KEY_HOST).remove(KEY_PORT).remove(KEY_NAME);
    }

    static LanPc load(SharedPreferences p) {
        String fp = p.getString(KEY_FP, null);
        String host = p.getString(KEY_HOST, null);
        if (fp == null || host == null || !fp.matches("[0-9a-f]{64}")) return null;
        return new LanPc(fp, host, p.getInt(KEY_PORT, MainActivity.LAN_PORT), p.getString(KEY_NAME, null));
    }

    static LanPc fromUrl(String url, String fp, String name) {
        Uri u = Uri.parse(url);
        int port = u.getPort() > 0 ? u.getPort() : MainActivity.LAN_PORT;
        return new LanPc(fp, u.getHost(), port, name);
    }
}
