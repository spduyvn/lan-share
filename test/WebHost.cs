// Chạy riêng máy chủ web để thử: WebHost.exe PORT THU_MUC [ask-no]
using System;
using System.IO;
using System.Threading;

static class WebHost
{
    static void Main(string[] args)
    {
        var folder = args[1];
        Directory.CreateDirectory(folder);
        var web = new WebShare { Folder = () => Path.Combine(folder, "inbox"), Computer = "Laptop <thu>" };
        if (args.Length > 2) web.Approve = info => false;
        web.Arrived = info => Console.WriteLine(info.Text != null ? "TEXT " + info.Text
            : "FILE " + Path.GetFileName(info.Path) + " " + info.Count + " " + info.BatchId);
        var shared = Path.Combine(folder, "bao cao.pdf");
        File.WriteAllText(shared, "noi dung pdf");
        web.Share(shared);
        web.Note = "Chu tu laptop </script><b>x</b>";
        web.Connected = address => Console.WriteLine("CONNECT " + address);
        web.Start(int.Parse(args[0]));
        var landing = new Landing { Apk = () => new byte[] { 80, 75, 3, 4 } };
        landing.Start(int.Parse(args[0]) + 1000);
        Console.WriteLine("TOKEN " + web.Token);
        Thread.Sleep(Timeout.Infinite);
    }
}
