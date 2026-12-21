// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Froststrap.Integrations.AccountManager;
using Froststrap.Services;

namespace Froststrap.Integrations.Cloud;

internal sealed class CloudCredentialStore : ICloudCredentialStore
{
    private const string CredentialPrefix = "FroststrapCloud:";
    private const string SecretToolService = "froststrap-cloud";
    private const string MacService = "xyz.froststrap.cloud";

    public async Task<CloudTokenSet?> GetAsync(string environment, string accountId, string deviceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string? value;
        if (OperatingSystem.IsWindows())
        {
            value = CredentialStore.TryGet(CredentialPrefix + BuildKey(environment, accountId, deviceId), out string stored)
                ? stored : null;
        }
        else if (OperatingSystem.IsLinux())
        {
            value = await RunSecretToolAsync("lookup", environment, accountId, deviceId, null, ct);
        }
        else if (OperatingSystem.IsMacOS())
        {
            value = MacKeychain.Get(MacService, BuildKey(environment, accountId, deviceId));
        }
        else
        {
            throw new PlatformNotSupportedException("Secure Cloud credential storage is unavailable on this platform.");
        }

        if (string.IsNullOrEmpty(value))
            return null;
        return JsonHelper.Deserialize<CloudTokenSet>(value)
            ?? throw new InvalidDataException("Stored Cloud credentials are invalid.");
    }

    public async Task StoreAsync(string environment, string accountId, string deviceId, CloudTokenSet tokens, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        string value = JsonHelper.Serialize(tokens);
        ct.ThrowIfCancellationRequested();

        if (OperatingSystem.IsWindows())
        {
            if (!CredentialStore.Set(CredentialPrefix + BuildKey(environment, accountId, deviceId), value))
                throw new InvalidOperationException("Windows Credential Manager could not save Cloud credentials.");
            return;
        }
        if (OperatingSystem.IsLinux())
        {
            await RunSecretToolAsync("store", environment, accountId, deviceId, value, ct);
            return;
        }
        if (OperatingSystem.IsMacOS())
        {
            MacKeychain.Set(MacService, BuildKey(environment, accountId, deviceId), value);
            return;
        }

        throw new PlatformNotSupportedException("Secure Cloud credential storage is unavailable on this platform.");
    }

    public async Task DeleteAsync(string environment, string accountId, string deviceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows())
        {
            if (!CredentialStore.Remove(CredentialPrefix + BuildKey(environment, accountId, deviceId)))
                throw new InvalidOperationException("Windows Credential Manager could not remove Cloud credentials.");
            return;
        }
        if (OperatingSystem.IsLinux())
        {
            await RunSecretToolAsync("clear", environment, accountId, deviceId, null, ct);
            return;
        }
        if (OperatingSystem.IsMacOS())
        {
            MacKeychain.Delete(MacService, BuildKey(environment, accountId, deviceId));
            return;
        }

        throw new PlatformNotSupportedException("Secure Cloud credential storage is unavailable on this platform.");
    }

    private static string BuildKey(string environment, string accountId, string deviceId)
        => $"{environment}:{accountId}:{deviceId}";

    private static async Task<string?> RunSecretToolAsync(
        string operation,
        string environment,
        string accountId,
        string deviceId,
        string? secret,
        CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo("secret-tool")
        {
            UseShellExecute = false,
            RedirectStandardInput = operation == "store",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(operation);
        if (operation == "store")
        {
            startInfo.ArgumentList.Add("--label=Froststrap Cloud API credentials");
        }
        startInfo.ArgumentList.Add("service");
        startInfo.ArgumentList.Add(SecretToolService);
        startInfo.ArgumentList.Add("environment");
        startInfo.ArgumentList.Add(environment);
        startInfo.ArgumentList.Add("account");
        startInfo.ArgumentList.Add(accountId);
        startInfo.ArgumentList.Add("device");
        startInfo.ArgumentList.Add(deviceId);

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Secret Service did not start.");
            Task<string> outputTask = process.StandardOutput.ReadToEndAsync(ct);
            Task<string> errorTask = process.StandardError.ReadToEndAsync(ct);
            if (operation == "store")
            {
                await process.StandardInput.WriteAsync(secret.AsMemory(), ct);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(ct);
            string output = await outputTask;
            string error = await errorTask;
            if (process.ExitCode == 0)
                return operation == "lookup" ? output : null;
            if (operation == "lookup" && string.IsNullOrWhiteSpace(error) && string.IsNullOrWhiteSpace(output))
                return null;
            if (operation == "clear" && string.IsNullOrWhiteSpace(error))
                return null;
            throw new InvalidOperationException("Secret Service rejected the Cloud credential operation.");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("Secret Service is unavailable; Cloud credentials were not stored.", ex);
        }
    }

    private static class MacKeychain
    {
        private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
        private const string CoreFoundationFramework = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const uint Utf8 = 0x08000100;
        private const int ItemNotFound = -25300;
        private const int DuplicateItem = -25299;
        private static readonly IntPtr Security = NativeLibrary.Load(SecurityFramework);
        private static readonly IntPtr CoreFoundation = NativeLibrary.Load(CoreFoundationFramework);

        public static string? Get(string service, string account)
        {
            using var query = CreateDictionary();
            AddGenericPasswordClass(query);
            query.AddString("kSecAttrService", service);
            query.AddString("kSecAttrAccount", account);
            query.AddReference("kSecReturnData", Constant(CoreFoundation, "kCFBooleanTrue"), Security);
            query.AddConstant("kSecMatchLimit", "kSecMatchLimitOne", Security);

            int status = SecItemCopyMatching(query.Handle, out IntPtr result);
            if (status == ItemNotFound)
                return null;
            EnsureSuccess(status);
            try
            {
                nint length = CFDataGetLength(result);
                IntPtr bytes = CFDataGetBytePtr(result);
                if (length <= 0 || bytes == IntPtr.Zero)
                    return null;
                byte[] buffer = new byte[checked((int)length)];
                Marshal.Copy(bytes, buffer, 0, buffer.Length);
                return Encoding.UTF8.GetString(buffer);
            }
            finally
            {
                CFRelease(result);
            }
        }

        public static void Set(string service, string account, string secret)
        {
            byte[] data = Encoding.UTF8.GetBytes(secret);
            using var identity = CreateDictionary();
            AddGenericPasswordClass(identity);
            identity.AddString("kSecAttrService", service);
            identity.AddString("kSecAttrAccount", account);

            IntPtr dataRef = CFDataCreate(IntPtr.Zero, data, data.Length);
            if (dataRef == IntPtr.Zero)
                throw new InvalidOperationException("macOS Keychain could not encode Cloud credentials.");
            try
            {
                using var updates = CreateDictionary();
                updates.AddConstant("kSecValueData", dataRef, Security);
                int status = SecItemUpdate(identity.Handle, updates.Handle);
                if (status == ItemNotFound)
                {
                    using var add = CreateDictionary();
                    AddGenericPasswordClass(add);
                    add.AddString("kSecAttrService", service);
                    add.AddString("kSecAttrAccount", account);
                    add.AddConstant("kSecValueData", dataRef, Security);
                    status = SecItemAdd(add.Handle, IntPtr.Zero);
                    if (status == DuplicateItem)
                        status = SecItemUpdate(identity.Handle, updates.Handle);
                }
                EnsureSuccess(status);
            }
            finally
            {
                CFRelease(dataRef);
            }
        }

        public static void Delete(string service, string account)
        {
            using var query = CreateDictionary();
            AddGenericPasswordClass(query);
            query.AddString("kSecAttrService", service);
            query.AddString("kSecAttrAccount", account);
            int status = SecItemDelete(query.Handle);
            if (status != ItemNotFound)
                EnsureSuccess(status);
        }

        private static void AddGenericPasswordClass(CfDictionary dictionary)
            => dictionary.AddConstant("kSecClass", "kSecClassGenericPassword", Security);

        private static CfDictionary CreateDictionary()
        {
            IntPtr keyCallbacks = NativeLibrary.GetExport(CoreFoundation, "kCFTypeDictionaryKeyCallBacks");
            IntPtr valueCallbacks = NativeLibrary.GetExport(CoreFoundation, "kCFTypeDictionaryValueCallBacks");
            IntPtr handle = CFDictionaryCreateMutable(IntPtr.Zero, 0, keyCallbacks, valueCallbacks);
            return handle == IntPtr.Zero
                ? throw new InvalidOperationException("macOS Keychain query could not be created.")
                : new CfDictionary(handle);
        }

        private static IntPtr Constant(IntPtr library, string name)
        {
            IntPtr address = NativeLibrary.GetExport(library, name);
            IntPtr value = Marshal.ReadIntPtr(address);
            return value == IntPtr.Zero
                ? throw new InvalidOperationException("macOS Keychain constant is unavailable.")
                : value;
        }

        private static void EnsureSuccess(int status)
        {
            if (status != 0)
                throw new InvalidOperationException($"macOS Keychain operation failed ({status}).");
        }

        private sealed class CfDictionary(IntPtr handle) : IDisposable
        {
            public IntPtr Handle { get; } = handle;

            public void AddString(string keyName, string value)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(value + "\0");
                IntPtr buffer = Marshal.AllocHGlobal(utf8.Length);
                try
                {
                    Marshal.Copy(utf8, 0, buffer, utf8.Length);
                    IntPtr valueRef = CFStringCreateWithCString(IntPtr.Zero, buffer, Utf8);
                    if (valueRef == IntPtr.Zero)
                        throw new InvalidOperationException("macOS Keychain value could not be encoded.");
                    try { CFDictionarySetValue(Handle, Constant(Security, keyName), valueRef); }
                    finally { CFRelease(valueRef); }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            public void AddConstant(string keyName, string valueName, IntPtr library)
                => AddConstant(keyName, Constant(library, valueName), library);

            public void AddConstant(string keyName, IntPtr valueRef, IntPtr library)
                => CFDictionarySetValue(Handle, Constant(library, keyName), valueRef);

            public void AddReference(string keyName, IntPtr valueRef, IntPtr keyLibrary)
                => CFDictionarySetValue(Handle, Constant(keyLibrary, keyName), valueRef);

            public void Dispose() => CFRelease(Handle);
        }

        [DllImport(SecurityFramework, EntryPoint = "SecItemAdd")]
        private static extern int SecItemAdd(IntPtr attributes, IntPtr result);
        [DllImport(SecurityFramework, EntryPoint = "SecItemCopyMatching")]
        private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);
        [DllImport(SecurityFramework, EntryPoint = "SecItemUpdate")]
        private static extern int SecItemUpdate(IntPtr query, IntPtr attributesToUpdate);
        [DllImport(SecurityFramework, EntryPoint = "SecItemDelete")]
        private static extern int SecItemDelete(IntPtr query);
        [DllImport(CoreFoundationFramework, EntryPoint = "CFStringCreateWithCString")]
        private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, IntPtr value, uint encoding);
        [DllImport(CoreFoundationFramework, EntryPoint = "CFDataCreate")]
        private static extern IntPtr CFDataCreate(IntPtr allocator, [In] byte[] bytes, nint length);
        [DllImport(CoreFoundationFramework, EntryPoint = "CFDataGetLength")]
        private static extern nint CFDataGetLength(IntPtr data);
        [DllImport(CoreFoundationFramework, EntryPoint = "CFDataGetBytePtr")]
        private static extern IntPtr CFDataGetBytePtr(IntPtr data);
        [DllImport(CoreFoundationFramework, EntryPoint = "CFDictionaryCreateMutable")]
        private static extern IntPtr CFDictionaryCreateMutable(IntPtr allocator, nint capacity, IntPtr keyCallBacks, IntPtr valueCallBacks);
        [DllImport(CoreFoundationFramework, EntryPoint = "CFDictionarySetValue")]
        private static extern void CFDictionarySetValue(IntPtr dictionary, IntPtr key, IntPtr value);
        [DllImport(CoreFoundationFramework, EntryPoint = "CFRelease")]
        private static extern void CFRelease(IntPtr value);
    }
}
