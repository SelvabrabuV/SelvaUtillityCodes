package com.treeckoremote.app;

import java.io.ByteArrayOutputStream;
import java.io.Closeable;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * A tiny HTTPS tunnel (HTTP CONNECT proxy) on 127.0.0.1 used only by this app's WebView.
 *
 * The WebView always opens the PC under one fixed name (for example
 * https://pc-2f962d4d0ddf.treecko.home.arpa:47801). Browsers keep the phone's device key per
 * origin, so a fixed name keeps the pairing when the PC's IP address changes. This proxy turns
 * that name into the PC's current address and, when the address stops answering, asks the
 * {@link Resolver} to find the PC again before giving up. TLS stays end to end between the
 * WebView and the PC; the proxy only forwards bytes. Requests for any other host are refused.
 */
final class LocalProxy implements Closeable {
    interface Resolver {
        /** The PC's last known address. */
        String currentHost();

        /** Finds the PC again (blocking, a few seconds). Returns its new address or null. */
        String rediscover();
    }

    private final ServerSocket server;
    private final String stableHost;
    private final Resolver resolver;
    private final ExecutorService threads = Executors.newCachedThreadPool();
    private volatile boolean closed;

    LocalProxy(String stableHost, Resolver resolver) throws IOException {
        this.stableHost = stableHost.toLowerCase(Locale.ROOT);
        this.resolver = resolver;
        server = new ServerSocket(0, 64, InetAddress.getByName("127.0.0.1"));
        threads.execute(this::acceptLoop);
    }

    int port() {
        return server.getLocalPort();
    }

    String stableHost() {
        return stableHost;
    }

    private void acceptLoop() {
        while (!closed) {
            try {
                Socket client = server.accept();
                threads.execute(() -> handle(client));
            } catch (IOException e) {
                if (closed) return;
            }
        }
    }

    private void handle(Socket client) {
        Socket upstream = null;
        try {
            client.setSoTimeout(20000);
            InputStream in = client.getInputStream();
            OutputStream out = client.getOutputStream();
            String requestLine = readLine(in);
            //noinspection StatementWithEmptyBody
            while (!readLine(in).isEmpty()) {
                // skip headers
            }
            String[] parts = requestLine.split(" ");
            if (parts.length < 2 || !"CONNECT".equals(parts[0])) {
                reply(out, "405 Method Not Allowed");
                return;
            }
            int colon = parts[1].lastIndexOf(':');
            String host = colon > 0 ? parts[1].substring(0, colon) : parts[1];
            int port = colon > 0 ? Integer.parseInt(parts[1].substring(colon + 1)) : 443;
            if (!stableHost.equals(host.toLowerCase(Locale.ROOT))) {
                reply(out, "403 Forbidden");
                return;
            }
            upstream = connect(resolver.currentHost(), port);
            if (upstream == null) {
                String found = resolver.rediscover();
                if (found != null) upstream = connect(found, port);
            }
            if (upstream == null) {
                reply(out, "502 Bad Gateway");
                return;
            }
            out.write("HTTP/1.1 200 Connection Established\r\n\r\n".getBytes(StandardCharsets.US_ASCII));
            out.flush();
            client.setSoTimeout(0);
            upstream.setSoTimeout(0);
            upstream.setTcpNoDelay(true);
            client.setTcpNoDelay(true);
            Socket up = upstream;
            threads.execute(() -> pipe(client, up));
            pipe(up, client);
        } catch (Exception ignored) {
            // the connection ends
        } finally {
            closeQuietly(client);
            closeQuietly(upstream);
        }
    }

    private static Socket connect(String host, int port) {
        if (host == null) return null;
        Socket s = new Socket();
        try {
            s.connect(new InetSocketAddress(host, port), 2500);
            return s;
        } catch (IOException e) {
            closeQuietly(s);
            return null;
        }
    }

    private static void pipe(Socket from, Socket to) {
        byte[] buf = new byte[32 * 1024];
        try {
            InputStream in = from.getInputStream();
            OutputStream out = to.getOutputStream();
            int n;
            while ((n = in.read(buf)) >= 0) {
                out.write(buf, 0, n);
                out.flush();
            }
        } catch (IOException ignored) {
            // one side closed
        } finally {
            closeQuietly(from);
            closeQuietly(to);
        }
    }

    private static String readLine(InputStream in) throws IOException {
        ByteArrayOutputStream line = new ByteArrayOutputStream();
        int c;
        while ((c = in.read()) >= 0) {
            if (c == '\n') break;
            if (c != '\r') line.write(c);
            if (line.size() > 8192) throw new IOException("header line too long");
        }
        if (c < 0 && line.size() == 0) throw new IOException("closed");
        return line.toString(StandardCharsets.US_ASCII.name());
    }

    private static void reply(OutputStream out, String status) throws IOException {
        out.write(("HTTP/1.1 " + status + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n").getBytes(StandardCharsets.US_ASCII));
        out.flush();
    }

    private static void closeQuietly(Socket s) {
        if (s == null) return;
        try {
            s.close();
        } catch (IOException ignored) {
            // already closed
        }
    }

    @Override
    public void close() {
        closed = true;
        try {
            server.close();
        } catch (IOException ignored) {
            // already closed
        }
        threads.shutdownNow();
    }
}
