using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Skypro.Core.Native;

namespace Skypro.Core.Common
{
    public static class NamedPipeHelper
    {
        public static IntPtr CreateSecuredPipe(string pipeName, bool messageMode, uint maxInstances, uint bufferSize)
        {
            string sddl = UuidStorage.BuildCurrentUserPipeSddl();
            IntPtr sd = IntPtr.Zero;
            uint sdSize = 0u;
            if (!Win32Native.ConvertStringSecurityDescriptorToSecurityDescriptorW(
                sddl,
                Win32Native.SDDL_REVISION_1,
                out sd,
                out sdSize))
            {
                return Win32Native.INVALID_HANDLE_VALUE;
            }

            try
            {
                Win32Native.SECURITY_ATTRIBUTES sa = new Win32Native.SECURITY_ATTRIBUTES();
                sa.nLength = (uint)Marshal.SizeOf(typeof(Win32Native.SECURITY_ATTRIBUTES));
                sa.lpSecurityDescriptor = sd;
                sa.bInheritHandle = false;

                uint pipeMode = Win32Native.PIPE_WAIT | Win32Native.PIPE_REJECT_REMOTE_CLIENTS;
                if (messageMode)
                {
                    pipeMode |= Win32Native.PIPE_TYPE_MESSAGE | Win32Native.PIPE_READMODE_MESSAGE;
                }
                else
                {
                    pipeMode |= Win32Native.PIPE_TYPE_BYTE | Win32Native.PIPE_READMODE_BYTE;
                }

                return Win32Native.CreateNamedPipeW(
                    pipeName,
                    Win32Native.PIPE_ACCESS_DUPLEX,
                    pipeMode,
                    maxInstances,
                    bufferSize,
                    bufferSize,
                    0u,
                    ref sa);
            }
            finally
            {
                if (sd != IntPtr.Zero)
                {
                    Win32Native.LocalFree(sd);
                }
            }
        }

        public static IntPtr ConnectClient(string pipeName, uint timeoutMs)
        {
            int attempts = 0;
            int notFoundRetries = 0;
            while (attempts < 6)
            {
                attempts++;
                IntPtr h = Win32Native.CreateFileW(
                    pipeName,
                    Win32Native.GENERIC_READ | Win32Native.GENERIC_WRITE,
                    0u,
                    IntPtr.Zero,
                    Win32Native.OPEN_EXISTING,
                    Win32Native.FILE_ATTRIBUTE_NORMAL,
                    IntPtr.Zero);

                if (h != Win32Native.INVALID_HANDLE_VALUE && h != IntPtr.Zero)
                {
                    return h;
                }

                int err = Marshal.GetLastWin32Error();
                if (err == (int)Win32Native.ERROR_PIPE_BUSY)
                {
                    if (!Win32Native.WaitNamedPipeW(pipeName, timeoutMs))
                    {
                        return Win32Native.INVALID_HANDLE_VALUE;
                    }
                    continue;
                }
                if (err == (int)Win32Native.ERROR_FILE_NOT_FOUND && notFoundRetries < 3)
                {
                    // Guard against brief accept-loop turnover window between back-to-back requests
                    notFoundRetries++;
                    System.Threading.Thread.Sleep(5 * notFoundRetries);
                    continue;
                }
                return Win32Native.INVALID_HANDLE_VALUE;
            }
            return Win32Native.INVALID_HANDLE_VALUE;
        }

        public static bool ReadExact(IntPtr hPipe, byte[] buffer, int count)
        {
            int total = 0;
            byte[] chunk = null;
            while (total < count)
            {
                int remaining = count - total;
                byte[] target = total == 0 && remaining == buffer.Length ? buffer : (chunk = new byte[remaining]);
                uint read = 0u;
                bool ok = Win32Native.ReadFile(hPipe, target, (uint)remaining, out read, IntPtr.Zero);
                if (!ok || read == 0u)
                {
                    return false;
                }
                if (!object.ReferenceEquals(target, buffer))
                {
                    Buffer.BlockCopy(target, 0, buffer, total, (int)read);
                }
                total += (int)read;
            }
            return true;
        }

        public static bool WriteAll(IntPtr hPipe, byte[] data, int count)
        {
            if (count <= 0)
            {
                return true;
            }
            if (count == data.Length)
            {
                uint written;
                return Win32Native.WriteFile(hPipe, data, (uint)count, out written, IntPtr.Zero) &&
                       written == (uint)count;
            }
            byte[] slice = new byte[count];
            Buffer.BlockCopy(data, 0, slice, 0, count);
            uint w;
            return Win32Native.WriteFile(hPipe, slice, (uint)count, out w, IntPtr.Zero) &&
                   w == (uint)count;
        }

        public static string ReadLineUtf8(IntPtr hPipe, int maxBytes)
        {
            MemoryStream ms = new MemoryStream(256);
            byte[] single = new byte[1];
            while (ms.Length < maxBytes)
            {
                uint read = 0u;
                bool ok = Win32Native.ReadFile(hPipe, single, 1u, out read, IntPtr.Zero);
                if (!ok || read == 0u)
                {
                    break;
                }
                byte b = single[0];
                if (b == (byte)'\n')
                {
                    break;
                }
                if (b != (byte)'\r')
                {
                    ms.WriteByte(b);
                }
            }
            if (ms.Length == 0)
            {
                return null;
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public static bool WriteLineUtf8(IntPtr hPipe, string line)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
            bool ok = WriteAll(hPipe, bytes, bytes.Length);
            Win32Native.FlushFileBuffers(hPipe);
            return ok;
        }
    }
}
