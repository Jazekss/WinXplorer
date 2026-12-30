using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WinXplorer.Models;

namespace WinXplorer.Services
{
    /// <summary>
    /// Phones are read in a small process of their own (WinXplorer.exe --device-helper). When a phone is plugged in again or
    /// its USB mode changes ("Charging" → "File transfer") while Windows is reading it, that read never comes back, and the
    /// program that asked can't read the phone any more until it is restarted – a new process can at once. So a helper that
    /// stops answering is ended and a fresh one asked, and WinXplorer itself never gets stuck.
    /// </summary>
    public static class DeviceHelper
    {
        /// <summary>True in the helper process itself: there ShellDevices talks to Windows directly.</summary>
        public static bool IsHelper { get; private set; }

        public sealed class Request
        {
            public string Op { get; set; }        // devices | list | item
            public string Path { get; set; }
            public byte[] Id { get; set; }        // the shell's own id of the path, when known
            public bool Hidden { get; set; }
        }

        public sealed class Reply
        {
            public string Name { get; set; }
            public string Path { get; set; }
            public byte[] Id { get; set; }
            public bool Dir { get; set; }
            public long Size { get; set; }
            public long Modified { get; set; }
            public long Created { get; set; }
            public int Stores { get; set; } = -1;   // devices: how many storages it shows (0 = locked / only charging)
            public bool End { get; set; }
            public string Error { get; set; }
        }

        // ---------------- the helper process ----------------
        public static void RunHelper()
        {
            IsHelper = true;
            using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            void Send(Reply r) => output.WriteLine(JsonSerializer.Serialize(r));
            string line;
            while ((line = input.ReadLine()) != null)   // ends when WinXplorer closes
            {
                try
                {
                    ShellDevices.Serve(JsonSerializer.Deserialize<Request>(line), Send);
                    Send(new Reply { End = true });
                }
                catch (IOException) when (!output.BaseStream.CanWrite) { return; }
                catch (Exception ex) { Send(new Reply { End = true, Error = ex.Message }); }
            }
        }

        // ---------------- WinXplorer's side ----------------
        private static readonly SemaphoreSlim _turn = new(1, 1);
        private static Process _proc;
        private static Timer _idle;
        private const int IdleMs = 60000;

        /// <summary>
        /// Asks the helper; every item is handed over as it arrives. A helper silent for <paramref name="silenceMs"/> is
        /// replaced and asked once more. Throws TimeoutException when the phone doesn't answer the new one either.
        /// </summary>
        public static void Ask(Request q, Action<Reply> item, int silenceMs, CancellationToken ct = default)
        {
            _turn.Wait(ct);
            try
            {
                for (int attempt = 0; ; attempt++)
                {
                    int got = 0;
                    try { Run(q, r => { got++; item(r); }, silenceMs, ct); return; }
                    catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException or ObjectDisposedException)
                    {
                        Stop();
                        if (attempt > 0 || got > 0) throw new TimeoutException(Loc.T("PhoneNotResponding"), ex);
                    }
                    catch (OperationCanceledException) { Stop(); throw; }   // mid-answer: the rest would be read as the next answer
                }
            }
            finally
            {
                _idle ??= new Timer(_ => { if (_turn.Wait(0)) try { Stop(); } finally { _turn.Release(); } });
                _idle.Change(IdleMs, Timeout.Infinite);
                _turn.Release();
            }
        }

        /// <summary>A phone came or went: the next question goes to a new helper, with a new connection to the phone.</summary>
        public static void Renew()
        {
            _turn.Wait();
            try { Stop(); } finally { _turn.Release(); }
        }

        private static void Run(Request q, Action<Reply> item, int silenceMs, CancellationToken ct)
        {
            var p = Start();
            p.StandardInput.WriteLine(JsonSerializer.Serialize(q));
            p.StandardInput.Flush();
            while (true)
            {
                var read = p.StandardOutput.ReadLineAsync();
                if (!read.Wait(silenceMs, ct)) throw new TimeoutException();
                if (read.Result == null) throw new IOException("Device helper ended");
                var r = JsonSerializer.Deserialize<Reply>(read.Result);
                if (r.End)
                {
                    if (r.Error != null) throw new DirectoryNotFoundException(r.Error);
                    return;
                }
                item(r);
            }
        }

        private static Process Start()
        {
            if (_proc is { HasExited: false }) return _proc;
            Stop();
            var exe = Path.Combine(Path.GetDirectoryName(typeof(DeviceHelper).Assembly.Location) ?? AppContext.BaseDirectory, "WinXplorer.exe");
            var utf8 = new UTF8Encoding(false);
            _proc = Process.Start(new ProcessStartInfo(exe, "--device-helper " + Environment.ProcessId)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = utf8, StandardOutputEncoding = utf8,
            });
            return _proc;
        }

        private static void Stop()
        {
            var p = _proc;
            _proc = null;
            if (p == null) return;
            try { if (!p.HasExited) p.Kill(); } catch { }
            // not disposed at once: an abandoned read may still be waiting on its output
            _ = Task.Delay(2000).ContinueWith(_ => { try { p.Dispose(); } catch { } });
        }

        // ---------------- is there any phone at all? ----------------
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_List_SizeW(out uint len, ref Guid cls, string dev, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_ListW(ref Guid cls, string dev, char[] buf, uint len, uint flags);

        /// <summary>Portable devices Windows knows of right now, without asking the devices (USB sticks and drives left out).</summary>
        public static string Plugged()
        {
            try
            {
                var wpd = new Guid("6AC27878-A6FA-4155-BA85-F98F491D4F33");
                if (CM_Get_Device_Interface_List_SizeW(out var len, ref wpd, null, 0) != 0 || len <= 1) return "";
                var buf = new char[len];
                if (CM_Get_Device_Interface_ListW(ref wpd, null, buf, len, 0) != 0) return "";
                var list = new List<string>();
                foreach (var s in new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                    if (!s.Contains("wpdbusenum", StringComparison.OrdinalIgnoreCase)) list.Add(s);
                return string.Join("|", list);
            }
            catch { return "?"; }
        }
    }
}
