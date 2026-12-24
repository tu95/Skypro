using System;
using System.Threading;
using Skypro.Core.Common;
using Skypro.Core.Vhid;

namespace Skypro.Bridge
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            string pipeName = UuidStorage.DefaultBridgePipeName;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--pipe" && i + 1 < args.Length)
                {
                    pipeName = args[++i];
                }
            }

            Action<string> log = delegate(string msg)
            {
                Console.WriteLine("[" + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + msg);
            };

            log("SkyproHIDBridge starting (" + WinCompat.Summary() + ")");
            ManualResetEvent exitEvent = new ManualResetEvent(false);

            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                exitEvent.Set();
            };

            using (IVhidBackend backend = VhidBridgeServer.CreateDefaultBackend(log))
            using (VhidBridgeServer server = new VhidBridgeServer(pipeName, backend, log))
            {
                server.Start();
                VhidBackendStatus st = backend.Probe();
                log("backend=" + st.Kind + " ready=" + st.IsFullyReady + " detail=" + st.Detail);
                exitEvent.WaitOne();
                server.Stop();
            }

            log("SkyproHIDBridge exited cleanly");
            return 0;
        }
    }
}
