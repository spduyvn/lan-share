using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

// Thiết bị đã ghép đôi. Mỗi cặp máy chung một khoá bí mật, dùng được cho cả hai chiều.
// File: dòng đầu là mã của máy này, sau đó mỗi dòng "mã TAB khoá TAB ip TAB tên".
public class Peer
{
    public string Id, Ip, Name;
    public byte[] Key;
    public override string ToString() { return Name; }
}

public class Peers
{
    readonly string path;
    readonly List<Peer> list = new List<Peer>();
    public readonly string MyId, MyName;
    public event Action Changed;

    public Peers(string path, string myName)
    {
        this.path = path;
        MyName = myName;
        var lines = File.Exists(path) ? File.ReadAllLines(path) : new string[0];
        MyId = lines.Length > 0 && lines[0].Length == 32 ? lines[0] : Hex(Random(16));
        foreach (var line in lines.Skip(1))
        {
            var part = line.Split(new[] { '\t' }, 4);
            if (part.Length == 4 && part[0].Length == 32 && part[1].Length == 32)
                list.Add(new Peer { Id = part[0], Key = Bytes(part[1]), Ip = part[2], Name = part[3] });
        }
        Write();
    }

    public List<Peer> All() { lock (list) return list.ToList(); }

    public byte[] Key(string id)
    {
        lock (list) return list.Where(p => p.Id == id).Select(p => p.Key).FirstOrDefault();
    }

    public void Save(string id, string name, string ip, byte[] key)
    {
        lock (list)
        {
            list.RemoveAll(p => p.Id == id);
            list.Add(new Peer { Id = id, Name = Clean(name), Ip = ip, Key = key });
            Write();
        }
        Notify();
    }

    // Máy đã lưu vừa xuất hiện: cập nhật IP và tên
    public void Seen(string id, string name, string ip)
    {
        lock (list)
        {
            var peer = list.FirstOrDefault(p => p.Id == id);
            if (peer == null || (peer.Ip == ip && peer.Name == Clean(name))) return;
            peer.Ip = ip;
            peer.Name = Clean(name);
            Write();
        }
        Notify();
    }

    public void Forget(string id)
    {
        lock (list) { list.RemoveAll(p => p.Id == id); Write(); }
        Notify();
    }

    void Notify() { if (Changed != null) Changed(); }

    void Write()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        File.WriteAllLines(path, new[] { MyId }.Concat(
            list.Select(p => p.Id + "\t" + Hex(p.Key) + "\t" + p.Ip + "\t" + p.Name)).ToArray());
    }

    static string Clean(string name) { return name.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }

    public static byte[] Random(int count)
    {
        var data = new byte[count];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
        return data;
    }

    public static string Hex(byte[] data) { return BitConverter.ToString(data).Replace("-", "").ToLowerInvariant(); }

    public static byte[] Bytes(string hex)
    {
        var data = new byte[hex.Length / 2];
        for (int i = 0; i < data.Length; i++) data[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return data;
    }
}
