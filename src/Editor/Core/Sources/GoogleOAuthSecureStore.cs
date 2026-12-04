#nullable enable
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace HolySheet.Core.Sources
{
    public interface IGoogleOAuthStore
    {
        string? Read(string key);

        void Write(string key, string value);

        void Delete(string key);
    }

    public sealed class GoogleOAuthSecureStore : IGoogleOAuthStore
    {
        public string? Read(string key)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return Mac.Read(key);
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return Windows.Read(key);
            return Linux("lookup", key, null);
        }

        public void Write(string key, string value)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) Mac.Write(key, value);
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) Windows.Write(key, value);
            else Linux("store --label=HolySheet", key, value);
        }

        public void Delete(string key)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) Mac.Delete(key);
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) Windows.Delete(key);
            else Linux("clear", key, null);
        }

        private static string? Linux(string operation, string key, string? value)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) throw new PlatformNotSupportedException("Google sign-in needs an OS credential store on this platform.");
            if (key.Length == 0 || key.Trim('a', 'b', 'c', 'd', 'e', 'f', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9').Length != 0)
            {
                throw new ArgumentException("The credential key must be a hexadecimal digest.", nameof(key));
            }

            var start = new ProcessStartInfo("/usr/bin/secret-tool", operation + " application holysheet key " + key)
            {
                UseShellExecute = false,
                RedirectStandardInput = value != null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            try
            {
                using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not open the OS credential store.");
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (value != null)
                {
                    process.StandardInput.Write(value);
                    process.StandardInput.Close();
                }

                if (!process.WaitForExit(15000))
                {
                    process.Kill();
                    throw new InvalidOperationException("The OS credential store did not respond. Unlock your keyring and try again.");
                }

                string text = output.GetAwaiter().GetResult();
                string errorText = error.GetAwaiter().GetResult();
                if (process.ExitCode == 0) return text.TrimEnd('\r', '\n');
                if (value == null && process.ExitCode == 1 && errorText.Length == 0) return null;
                throw new InvalidOperationException("The OS credential store is unavailable. Unlock your keyring and try again.");
            }
            catch (Win32Exception)
            {
                throw new InvalidOperationException("Google sign-in on Linux needs secret-tool (libsecret) and an unlocked desktop keyring.");
            }
        }

        private static class Mac
        {
            private const string Security = "/System/Library/Frameworks/Security.framework/Security";
            private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
            private static readonly byte[] Service = Encoding.UTF8.GetBytes("HolySheet.GoogleOAuth");
            private const int NotFound = -25300;

            [DllImport(Security)]
            private static extern int SecKeychainFindGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
                uint accountLength, byte[] account, out uint length, out IntPtr password, out IntPtr item);

            [DllImport(Security)]
            private static extern int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
                uint accountLength, byte[] account, uint length, byte[] password, IntPtr item);

            [DllImport(Security)]
            private static extern int SecKeychainItemModifyAttributesAndData(IntPtr item, IntPtr attributes, uint length, byte[] data);

            [DllImport(Security)]
            private static extern int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);

            [DllImport(Security)]
            private static extern int SecKeychainItemDelete(IntPtr item);

            [DllImport(CoreFoundation)]
            private static extern void CFRelease(IntPtr value);

            internal static string? Read(string key) => Access(key, null, false);

            internal static void Write(string key, string value) => Access(key, value, false);

            internal static void Delete(string key) => Access(key, null, true);

            private static string? Access(string key, string? value, bool delete)
            {
                byte[] account = Encoding.UTF8.GetBytes(key);
                int status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)Service.Length, Service,
                    (uint)account.Length, account, out uint length, out IntPtr password, out IntPtr item);
                try
                {
                    if (status != 0 && status != NotFound) Check(status);
                    if (value != null)
                    {
                        byte[] data = Encoding.UTF8.GetBytes(value);
                        try
                        {
                            Check(status == NotFound
                                ? SecKeychainAddGenericPassword(IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length, account, (uint)data.Length, data, IntPtr.Zero)
                                : SecKeychainItemModifyAttributesAndData(item, IntPtr.Zero, (uint)data.Length, data));
                        }
                        finally { Array.Clear(data, 0, data.Length); }
                        return null;
                    }

                    if (status == NotFound) return null;
                    if (delete) { Check(SecKeychainItemDelete(item)); return null; }
                    byte[] bytes = new byte[checked((int)length)];
                    try
                    {
                        Marshal.Copy(password, bytes, 0, bytes.Length);
                        return Encoding.UTF8.GetString(bytes);
                    }
                    finally { Array.Clear(bytes, 0, bytes.Length); }
                }
                finally
                {
                    if (password != IntPtr.Zero) SecKeychainItemFreeContent(IntPtr.Zero, password);
                    if (item != IntPtr.Zero) CFRelease(item);
                }
            }

            private static void Check(int status)
            {
                if (status != 0) throw new InvalidOperationException("Could not access the macOS Keychain (" + status + "). Unlock it and allow HolySheet to use it.");
            }
        }

        private static class Windows
        {
            private const int NotFound = 1168;

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct Credential
            {
                public uint Flags;
                public uint Type;
                public string TargetName;
                public string? Comment;
                public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
                public uint BlobSize;
                public IntPtr Blob;
                public uint Persist;
                public uint AttributeCount;
                public IntPtr Attributes;
                public string? TargetAlias;
                public string? UserName;
            }

            [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

            [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool CredWrite(ref Credential credential, uint flags);

            [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool CredDelete(string target, uint type, uint flags);

            [DllImport("advapi32.dll")]
            private static extern void CredFree(IntPtr credential);

            internal static string? Read(string key)
            {
                if (!CredRead("HolySheet.GoogleOAuth." + key, 1, 0, out IntPtr pointer))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == NotFound) return null;
                    throw new Win32Exception(error, "Could not read Windows Credential Manager.");
                }

                try
                {
                    Credential credential = Marshal.PtrToStructure<Credential>(pointer);
                    byte[] bytes = new byte[checked((int)credential.BlobSize)];
                    try
                    {
                        Marshal.Copy(credential.Blob, bytes, 0, bytes.Length);
                        return Encoding.UTF8.GetString(bytes);
                    }
                    finally { Array.Clear(bytes, 0, bytes.Length); }
                }
                finally { CredFree(pointer); }
            }

            internal static void Write(string key, string value)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(value);
                IntPtr blob = Marshal.AllocHGlobal(bytes.Length);
                try
                {
                    Marshal.Copy(bytes, 0, blob, bytes.Length);
                    var credential = new Credential { Type = 1, TargetName = "HolySheet.GoogleOAuth." + key, BlobSize = (uint)bytes.Length, Blob = blob, Persist = 2 };
                    if (!CredWrite(ref credential, 0)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not write Windows Credential Manager.");
                }
                finally
                {
                    Array.Clear(bytes, 0, bytes.Length);
                    Marshal.Copy(bytes, 0, blob, bytes.Length);
                    Marshal.FreeHGlobal(blob);
                }
            }

            internal static void Delete(string key)
            {
                if (CredDelete("HolySheet.GoogleOAuth." + key, 1, 0)) return;
                int error = Marshal.GetLastWin32Error();
                if (error != NotFound) throw new Win32Exception(error, "Could not remove the Windows credential.");
            }
        }
    }
}
