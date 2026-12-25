using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace OpenInGoogleDocs
{
    // Explorer starts one process per file. The first does the work; the others hand it their files and exit.
    static class SingleInstance
    {
        static readonly string Channel = "OpenInGoogleDocs-" + Environment.UserName;

        public static void Run(string[] files, Action<string[], Action<Func<string[], bool>>> main)
        {
            for (int attempt = 0; attempt < 40; attempt++)
            {
                using (var single = new Mutex(false, "Local\\" + Channel))
                {
                    bool first;
                    try { first = single.WaitOne(0); }
                    catch (AbandonedMutexException) { first = true; }
                    if (first)
                    {
                        try { main(files, take => new Thread(() => Listen(take)) { IsBackground = true }.Start()); }
                        finally { single.ReleaseMutex(); }
                        return;
                    }
                }
                if (HandOver(files)) return;
                Thread.Sleep(150); // the first one is still opening or already closing
            }
        }

        static bool HandOver(string[] files)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", Channel, PipeDirection.InOut))
                {
                    pipe.Connect(500);
                    var data = Encoding.UTF8.GetBytes(string.Join("\n", files) + "\n\n");
                    pipe.Write(data, 0, data.Length);
                    return pipe.ReadByte() == 1;
                }
            }
            catch (Exception e) when (e is IOException || e is TimeoutException || e is UnauthorizedAccessException) { return false; }
        }

        static void Listen(Func<string[], bool> take)
        {
            while (true)
                try
                {
                    using (var pipe = new NamedPipeServerStream(Channel, PipeDirection.InOut))
                    {
                        pipe.WaitForConnection();
                        var files = new List<string>();
                        var reader = new StreamReader(pipe, new UTF8Encoding(false));
                        for (string line; !string.IsNullOrEmpty(line = reader.ReadLine());) files.Add(line);
                        pipe.WriteByte((byte)(take(files.ToArray()) ? 1 : 0));
                        pipe.Flush();
                        // The client closes the pipe once it has read the answer.
                        pipe.ReadByte();
                    }
                }
                catch (IOException) { Thread.Sleep(50); }
        }
    }
}
