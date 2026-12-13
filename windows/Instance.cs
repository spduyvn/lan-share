using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

// Chỉ chạy một bản LanShare. Bản mở sau nhắn cho bản đang chạy qua named pipe (chỉ trong cùng tài khoản).
static class Instance
{
    static Mutex mutex;
    static readonly string Pipe = "LanShare-" + Environment.UserName;

    public static bool Acquire()
    {
        bool first;
        mutex = new Mutex(true, @"Local\LanShare-single", out first);
        return first;
    }

    // Đợi bản kia thoát hẳn
    public static bool Wait()
    {
        try { return mutex.WaitOne(10000); }
        catch (AbandonedMutexException) { return true; }
    }

    // Gửi một lệnh (mỗi dòng một phần), nhận một dòng trả lời; null nếu không liên lạc được
    public static string Ask(params string[] lines)
    {
        try
        {
            using (var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut))
            {
                pipe.Connect(3000);
                var writer = new StreamWriter(pipe, new UTF8Encoding(false));
                foreach (var line in lines) writer.WriteLine(line);
                writer.WriteLine();
                writer.Flush();
                return new StreamReader(pipe, Encoding.UTF8).ReadLine();
            }
        }
        catch (Exception) { return null; }
    }

    public static void Serve(Func<List<string>, string> handle)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using (var pipe = new NamedPipeServerStream(Pipe, PipeDirection.InOut, 1))
                    {
                        pipe.WaitForConnection();
                        var reader = new StreamReader(pipe, Encoding.UTF8);
                        var lines = new List<string>();
                        string line;
                        while (!string.IsNullOrEmpty(line = reader.ReadLine())) lines.Add(line);
                        if (lines.Count == 0) continue;
                        var writer = new StreamWriter(pipe, new UTF8Encoding(false));
                        writer.WriteLine(handle(lines));
                        writer.Flush();
                        pipe.WaitForPipeDrain();
                    }
                }
                catch (IOException) { Thread.Sleep(500); }
            }
        }) { IsBackground = true };
        thread.Start();
    }
}
