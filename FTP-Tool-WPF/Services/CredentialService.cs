using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FTP_Tool.Services
{
    // Simple wrapper for Windows Credential Manager using Cred* APIs.
    public class CredentialService
    {
        private static string MakeTarget(string host, string username, string category)
        {
            host ??= string.Empty;
            username ??= string.Empty;
            category ??= "ftp";
            return $"FTP-Tool:{category}:{host}:{username}";
        }

        public static void Save(string host, string username, string password, string category = "ftp")
        {
            // Validate parameters
            if (string.IsNullOrEmpty(category))
                throw new ArgumentException("Category cannot be null or empty", nameof(category));

            if (string.IsNullOrEmpty(password))
            {
                Delete(host, username, category);
                return;
            }

            var target = MakeTarget(host, username, category);

            IntPtr targetPtr = IntPtr.Zero;
            IntPtr userPtr = IntPtr.Zero;
            IntPtr blobPtr = IntPtr.Zero;
            try
            {
                targetPtr = Marshal.StringToCoTaskMemUni(target);
                userPtr = Marshal.StringToCoTaskMemUni(username ?? string.Empty);

                // CredentialBlob should be a byte buffer. We'll allocate Unicode bytes including trailing null.
                var blobSize = (uint)((password.Length + 1) * 2);
                blobPtr = Marshal.StringToCoTaskMemUni(password);

                var credential = new NativeMethods.CREDENTIAL
                {
                    Flags = 0,
                    Type = NativeMethods.CredentialType.Generic,
                    TargetName = targetPtr,
                    Comment = IntPtr.Zero,
                    LastWritten = default,
                    CredentialBlobSize = blobSize,
                    CredentialBlob = blobPtr,
                    Persist = NativeMethods.CredentialPersist.LocalMachine,
                    AttributeCount = 0,
                    Attributes = IntPtr.Zero,
                    TargetAlias = IntPtr.Zero,
                    UserName = userPtr
                };

                var result = NativeMethods.CredWrite(ref credential, 0);
                if (!result)
                {
                    // try again with per-session persistence (safer for non-admin users)
                    Trace.TraceWarning("CredWrite(LocalMachine) failed, attempting Session persist.");
                    credential.Persist = NativeMethods.CredentialPersist.Session;
                    try
                    {
                        result = NativeMethods.CredWrite(ref credential, 0);
                    }
                    catch (Exception sessionEx)
                    {
                        Trace.TraceError($"CredWrite(Session) exception: {sessionEx.Message}");
                    }

                    if (!result)
                    {
                        var error = Marshal.GetLastWin32Error();
                        Trace.TraceWarning($"CredWrite(Session) also failed. Error code: {error}. Credential not stored.");
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"CredentialService.Save exception: {ex.Message}");
                throw new InvalidOperationException($"Failed to save credential: {ex.Message}", ex);
            }
            finally
            {
                if (targetPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(targetPtr);
                if (userPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(userPtr);
                if (blobPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(blobPtr);
            }
        }

        public static (string Username, string Password)? Load(string host, string username, string category = "ftp")
        {
            // Validate parameters
            if (string.IsNullOrEmpty(category))
                throw new ArgumentException("Category cannot be null or empty", nameof(category));

            var target = MakeTarget(host, username, category);

            // Try reading the exact stored target first
            if (TryReadCredential(target, out var cred)) return cred;

            // As a fallback, try using trimmed host/username forms (normalize whitespace)
            var altTarget = MakeTarget((host ?? string.Empty).Trim(), (username ?? string.Empty).Trim(), category);
            if (altTarget != target && TryReadCredential(altTarget, out cred)) return cred;

            // Final fallback: enumerate credentials and look for ones with our prefix and matching category/host/username
            try
            {
                if (NativeMethods.CredEnumerate("FTP-Tool:*", 0, out var count, out var pCredentials))
                {
                    try
                    {
                        for (int i = 0; i < (int)count; i++)
                        {
                            var credPtr = Marshal.ReadIntPtr(pCredentials, i * IntPtr.Size);
                            if (credPtr == IntPtr.Zero) continue;
                            
                            var native = Marshal.PtrToStructure<NativeMethods.CREDENTIAL>(credPtr);
                            var targetName = Marshal.PtrToStringUni(native.TargetName) ?? string.Empty;
                            if (!targetName.StartsWith("FTP-Tool:", StringComparison.OrdinalIgnoreCase)) continue;

                            // Require new format: FTP-Tool:category:host:username
                            var parts = targetName.Split(new[] { ':' }, 4);
                            if (parts.Length < 4) continue;

                            var storedCategory = parts[1];
                            var storedHost = parts[2];
                            var storedUser = parts[3];

                            // Category must match
                            if (!string.Equals(storedCategory, category, StringComparison.OrdinalIgnoreCase)) continue;

                            // Require stricter matching: if both host and username are provided, require both to match.
                            // If only one is provided, match on that one. If neither provided, accept the first credential in the category.
                            var hostProvided = !string.IsNullOrEmpty(host);
                            var userProvided = !string.IsNullOrEmpty(username);

                            if (hostProvided && userProvided)
                            {
                                if (!string.Equals(storedHost, host, StringComparison.OrdinalIgnoreCase) || !string.Equals(storedUser, username, StringComparison.OrdinalIgnoreCase))
                                    continue;
                            }
                            else if (hostProvided)
                            {
                                if (!string.Equals(storedHost, host, StringComparison.OrdinalIgnoreCase)) continue;
                            }
                            else if (userProvided)
                            {
                                if (!string.Equals(storedUser, username, StringComparison.OrdinalIgnoreCase)) continue;
                            }
                            else
                            {
                                // neither provided: accept any credential in this category
                            }

                            string user = string.Empty;
                            if (native.UserName != IntPtr.Zero)
                                user = Marshal.PtrToStringUni(native.UserName) ?? string.Empty;

                            string pass = string.Empty;
                            if (native.CredentialBlob != IntPtr.Zero && native.CredentialBlobSize > 0)
                            {
                                pass = Marshal.PtrToStringUni(native.CredentialBlob) ?? string.Empty;
                            }

                            return (user, pass);
                        }
                    }
                    finally
                    {
                        NativeMethods.CredFree(pCredentials);
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"CredentialService.Load enumerate fallback error: {ex.Message}");
            }

            return null;
        }

        private static bool TryReadCredential(string target, out (string Username, string Password)? result)
        {
            result = null;
            if (NativeMethods.CredRead(target, NativeMethods.CredentialType.Generic, 0, out var credPtr))
            {
                try
                {
                    var native = Marshal.PtrToStructure<NativeMethods.CREDENTIAL>(credPtr);

                    string user = string.Empty;
                    if (native.UserName != IntPtr.Zero)
                        user = Marshal.PtrToStringUni(native.UserName) ?? string.Empty;

                    string pass = string.Empty;
                    if (native.CredentialBlob != IntPtr.Zero && native.CredentialBlobSize > 0)
                    {
                        pass = Marshal.PtrToStringUni(native.CredentialBlob) ?? string.Empty;
                    }

                    result = (user, pass);
                    return true;
                }
                catch (Exception ex)
                {
                    Trace.TraceError($"CredentialService.TryReadCredential error: {ex.Message}");
                }
                finally
                {
                    NativeMethods.CredFree(credPtr);
                }
            }
            return false;
        }

        public static void Delete(string host, string username, string category = "ftp")
        {
            // Validate parameters
            if (string.IsNullOrEmpty(category))
                throw new ArgumentException("Category cannot be null or empty", nameof(category));

            var target = MakeTarget(host, username, category);
            try
            {
                var result = NativeMethods.CredDelete(target, NativeMethods.CredentialType.Generic, 0);
                if (!result)
                {
                    var error = Marshal.GetLastWin32Error();
                    // Only log if it's not "credential not found" (error code 1168)
                    if (error != 1168)
                    {
                        Trace.TraceWarning($"CredDelete failed for target '{target}'. Error code: {error}");
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"CredentialService.Delete exception for target '{target}': {ex.Message}");
            }
        }

        // List saved credentials for the UI - now supports filtering by category or listing all
        public static (string Category, string Host, string Username)[] ListSavedCredentials(string? category = null)
        {
            var result = new List<(string Category, string Host, string Username)>();
            try
            {
                if (NativeMethods.CredEnumerate("FTP-Tool:*", 0, out var count, out var pCredentials))
                {
                    try
                    {
                        for (int i = 0; i < (int)count; i++)
                        {
                            var credPtr = Marshal.ReadIntPtr(pCredentials, i * IntPtr.Size);
                            if (credPtr == IntPtr.Zero) continue;
                            
                            var native = Marshal.PtrToStructure<NativeMethods.CREDENTIAL>(credPtr);
                            var targetName = Marshal.PtrToStringUni(native.TargetName) ?? string.Empty;
                            if (!targetName.StartsWith("FTP-Tool:", StringComparison.OrdinalIgnoreCase)) continue;

                            var parts = targetName.Split(new[] { ':' }, 4);
                            if (parts.Length < 4) continue; // require new format only

                            var storedCategory = parts[1];
                            var storedHost = parts[2];
                            var storedUser = parts[3];

                            // Filter by category if specified
                            if (!string.IsNullOrEmpty(category) && !string.Equals(storedCategory, category, StringComparison.OrdinalIgnoreCase)) 
                                continue;

                            result.Add((storedCategory, storedHost, storedUser));
                        }
                    }
                    finally
                    {
                        NativeMethods.CredFree(pCredentials);
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"CredentialService.ListSavedCredentials error: {ex.Message}");
            }

            return result.ToArray();
        }

        // Helper method to get all categories
        public static string[] GetAvailableCategories()
        {
            var categories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var allCredentials = ListSavedCredentials();
                foreach (var (category, _, _) in allCredentials)
                {
                    if (!string.IsNullOrEmpty(category))
                        categories.Add(category);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"CredentialService.GetAvailableCategories error: {ex.Message}");
            }
            return categories.ToArray();
        }

        private static class NativeMethods
        {
            public enum CredentialPersist : uint
            {
                Session = 1,
                LocalMachine = 2,
                Enterprise = 3
            }

            public enum CredentialType : uint
            {
                Generic = 1,
                DomainPassword = 2,
                DomainCertificate = 3,
                DomainVisiblePassword = 4,
                GenericCertificate = 5,
                DomainExtended = 6,
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct CREDENTIAL
            {
                public uint Flags;
                public CredentialType Type;
                public IntPtr TargetName;
                public IntPtr Comment;
                public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
                public uint CredentialBlobSize;
                public IntPtr CredentialBlob;
                public CredentialPersist Persist;
                public uint AttributeCount;
                public IntPtr Attributes;
                public IntPtr TargetAlias;
                public IntPtr UserName;
            }

            [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern bool CredWrite([In] ref CREDENTIAL Credential, [In] uint Flags);

            [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern bool CredRead(string target, CredentialType type, int flags, out IntPtr credential);

            [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern bool CredDelete(string target, CredentialType type, int flags);

            [DllImport("advapi32.dll", SetLastError = false)]
            public static extern void CredFree([In] IntPtr buffer);

            [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern bool CredEnumerate(string filter, int flags, out uint count, out IntPtr pCredentials);
        }
    }
}
