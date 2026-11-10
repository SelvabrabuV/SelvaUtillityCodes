package com.treeckoremote.app;

import android.annotation.SuppressLint;
import android.content.Context;
import android.net.ConnectivityManager;
import android.net.LinkAddress;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;

import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.security.MessageDigest;
import java.security.cert.Certificate;
import java.security.cert.X509Certificate;
import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.concurrent.ExecutorCompletionService;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;

import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509TrustManager;

/**
 * Finds "your PC" on the local network by its certificate, not by its address.
 *
 * The PC's IP address can change: a different Wi-Fi band or network name on the same router,
 * a new DHCP lease. The certificate fingerprint the app pinned does not change, so the app
 * reads the certificate at each candidate address and keeps the one that matches.
 */
final class PcFinder {
    private PcFinder() {
    }

    /**
     * Reads only the server certificate to compare its fingerprint with the pin; nothing is sent
     * over this connection. Trust is decided by that comparison, not by a certificate authority.
     */
    @SuppressLint({"CustomX509TrustManager", "TrustAllX509TrustManager"})
    private static final X509TrustManager READ_ONLY = new X509TrustManager() {
        @Override
        public void checkClientTrusted(X509Certificate[] chain, String authType) {
        }

        @Override
        public void checkServerTrusted(X509Certificate[] chain, String authType) {
        }

        @Override
        public X509Certificate[] getAcceptedIssuers() {
            return new X509Certificate[0];
        }
    };

    /** Lowercase hex SHA-256 of the certificate, or null if the address does not answer with TLS. */
    static String probeFingerprint(String host, int port, int timeoutMs) {
        try (Socket raw = new Socket()) {
            raw.connect(new InetSocketAddress(host, port), timeoutMs);
            raw.setSoTimeout(timeoutMs * 3);
            SSLContext ctx = SSLContext.getInstance("TLS");
            ctx.init(null, new TrustManager[]{READ_ONLY}, null);
            try (SSLSocket tls = (SSLSocket) ctx.getSocketFactory().createSocket(raw, host, port, true)) {
                tls.startHandshake();
                Certificate[] chain = tls.getSession().getPeerCertificates();
                return chain.length == 0 ? null : fingerprint(chain[0].getEncoded());
            }
        } catch (Exception e) {
            return null;
        }
    }

    static String fingerprint(byte[] der) {
        try {
            byte[] d = MessageDigest.getInstance("SHA-256").digest(der);
            StringBuilder sb = new StringBuilder(64);
            for (byte b : d) sb.append(String.format(Locale.ROOT, "%02x", b));
            return sb.toString();
        } catch (Exception e) {
            return null;
        }
    }

    /**
     * Looks for the PC with this certificate: first at its last known address, then at every
     * address of the phone's Wi-Fi or Ethernet networks (up to a /22). Returns its address or null.
     */
    static String find(Context context, String fp, int port, String lastHost) {
        if (lastHost != null && fp.equals(probeFingerprint(lastHost, port, 1500))) return lastHost;
        List<String> candidates = localCandidates(context);
        candidates.remove(lastHost);
        if (candidates.isEmpty()) return null;

        ExecutorService pool = Executors.newFixedThreadPool(48);
        try {
            ExecutorCompletionService<String> done = new ExecutorCompletionService<>(pool);
            List<Future<String>> futures = new ArrayList<>();
            for (String ip : candidates) {
                futures.add(done.submit(() -> fp.equals(probeFingerprint(ip, port, 600)) ? ip : null));
            }
            for (int i = 0; i < futures.size(); i++) {
                Future<String> f = done.poll(15, TimeUnit.SECONDS);
                if (f == null) break;
                String hit = f.get();
                if (hit != null) return hit;
            }
            return null;
        } catch (Exception e) {
            return null;
        } finally {
            pool.shutdownNow();
        }
    }

    /** Addresses on the phone's local networks, nearest first, skipping the phone itself. */
    @SuppressWarnings("deprecation")
    static List<String> localCandidates(Context context) {
        Set<String> out = new LinkedHashSet<>();
        ConnectivityManager cm = (ConnectivityManager) context.getSystemService(Context.CONNECTIVITY_SERVICE);
        if (cm == null) return new ArrayList<>(out);
        for (Network n : cm.getAllNetworks()) {
            NetworkCapabilities caps = cm.getNetworkCapabilities(n);
            if (caps == null || !(caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
                    || caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET))) continue;
            LinkProperties lp = cm.getLinkProperties(n);
            if (lp == null) continue;
            for (LinkAddress la : lp.getLinkAddresses()) {
                InetAddress a = la.getAddress();
                if (!(a instanceof Inet4Address) || a.isLoopbackAddress() || a.isLinkLocalAddress()) continue;
                int prefix = Math.max(la.getPrefixLength(), 22); // at most 1022 addresses
                if (prefix > 30) continue;
                int self = toInt(a.getAddress());
                int mask = prefix == 0 ? 0 : -1 << (32 - prefix);
                int network = self & mask;
                int size = 1 << (32 - prefix);
                // Nearest addresses first: home routers usually hand out neighbouring addresses.
                for (int d = 1; d < size; d++) {
                    for (int sign : new int[]{1, -1}) {
                        int ip = self + sign * d;
                        if ((ip & mask) != network) continue;
                        int hostPart = ip & ~mask;
                        if (hostPart == 0 || hostPart == size - 1) continue; // network and broadcast
                        out.add(toText(ip));
                    }
                }
            }
        }
        return new ArrayList<>(out);
    }

    private static int toInt(byte[] b) {
        return ((b[0] & 0xFF) << 24) | ((b[1] & 0xFF) << 16) | ((b[2] & 0xFF) << 8) | (b[3] & 0xFF);
    }

    private static String toText(int ip) {
        return ((ip >>> 24) & 0xFF) + "." + ((ip >>> 16) & 0xFF) + "." + ((ip >>> 8) & 0xFF) + "." + (ip & 0xFF);
    }
}
