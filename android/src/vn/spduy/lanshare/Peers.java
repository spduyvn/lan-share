package vn.spduy.lanshare;

import java.io.*;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.util.*;

/**
 * Thiết bị đã ghép đôi, cùng định dạng với windows/Peers.cs: dòng đầu là mã của máy này,
 * sau đó mỗi dòng "mã TAB khoá TAB ip TAB tên". Mỗi cặp máy chung một khoá, dùng cho cả hai chiều.
 */
public final class Peers {
    public static final class Peer {
        public final String id;
        public String ip, name;
        final byte[] key;

        Peer(String id, byte[] key, String ip, String name) {
            this.id = id;
            this.key = key;
            this.ip = ip;
            this.name = name;
        }
    }

    private final File file;
    private final List<Peer> list = new ArrayList<>();
    public final String myId, myName;
    private volatile Runnable changed;

    public Peers(File file, String myName) throws IOException {
        this.file = file;
        this.myName = myName;
        String id = null;
        if (file.exists()) {
            try (BufferedReader in = new BufferedReader(new InputStreamReader(new FileInputStream(file),
                    StandardCharsets.UTF_8))) {
                id = in.readLine();
                for (String line; (line = in.readLine()) != null; ) {
                    String[] part = line.split("\t", 4);
                    if (part.length == 4 && part[0].length() == 32 && part[1].length() == 32)
                        list.add(new Peer(part[0], bytes(part[1]), part[2], part[3]));
                }
            }
        }
        myId = id != null && id.length() == 32 ? id : hex(random(16));
        write();
    }

    public void onChanged(Runnable listener) {
        changed = listener;
    }

    public synchronized List<Peer> all() {
        return new ArrayList<>(list);
    }

    private Peer find(String id) {
        for (Peer p : list)
            if (p.id.equals(id)) return p;
        return null;
    }

    public synchronized byte[] key(String id) {
        Peer p = find(id);
        return p == null ? null : p.key;
    }

    public void save(String id, String name, String ip, byte[] key) throws IOException {
        synchronized (this) {
            list.remove(find(id));
            list.add(new Peer(id, key, ip, clean(name)));
            write();
        }
        fire();
    }

    /** Máy đã lưu vừa xuất hiện: cập nhật IP và tên. */
    public void seen(String id, String name, String ip) throws IOException {
        synchronized (this) {
            Peer p = find(id);
            if (p == null || (p.ip.equals(ip) && p.name.equals(clean(name)))) return;
            p.ip = ip;
            p.name = clean(name);
            write();
        }
        fire();
    }

    public void forget(String id) throws IOException {
        synchronized (this) {
            list.remove(find(id));
            write();
        }
        fire();
    }

    private void fire() {
        Runnable listener = changed;
        if (listener != null) listener.run();
    }

    private void write() throws IOException {
        try (Writer out = new OutputStreamWriter(new FileOutputStream(file), StandardCharsets.UTF_8)) {
            out.write(myId + "\n");
            for (Peer p : list) out.write(p.id + "\t" + hex(p.key) + "\t" + p.ip + "\t" + p.name + "\n");
        }
    }

    private static String clean(String name) {
        return name.replace('\t', ' ').replace('\r', ' ').replace('\n', ' ');
    }

    public static byte[] random(int count) {
        byte[] data = new byte[count];
        new SecureRandom().nextBytes(data);
        return data;
    }

    public static String hex(byte[] data) {
        StringBuilder s = new StringBuilder();
        for (byte b : data) s.append(String.format(Locale.US, "%02x", b & 255));
        return s.toString();
    }

    public static byte[] bytes(String hex) {
        byte[] data = new byte[hex.length() / 2];
        for (int i = 0; i < data.length; i++) data[i] = (byte) Integer.parseInt(hex.substring(i * 2, i * 2 + 2), 16);
        return data;
    }
}
