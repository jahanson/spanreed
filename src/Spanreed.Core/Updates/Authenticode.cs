using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;

namespace Spanreed.Core.Updates;

/// <summary>Checks a file's embedded Authenticode signature with WinVerifyTrust and names its signer.</summary>
[SupportedOSPlatform("windows")]
public static partial class Authenticode
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>The signer's simple name when the file's signature verifies and chains to a trusted root; otherwise null.</summary>
    public static string? Publisher(string path)
    {
        var pathPtr = Marshal.StringToHGlobalUni(path);
        var filePtr = IntPtr.Zero;
        try
        {
            var file = new WintrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WintrustFileInfo>(), pcwszFilePath = pathPtr };
            filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
            Marshal.StructureToPtr(file, filePtr, false);
            var data = new WintrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WintrustData>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE: the signature is timestamped; offline checks still work
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = filePtr,
                dwStateAction = 1, // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x1000, // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            var action = GenericVerifyV2;
            int status = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            try
            {
                if (status != 0) return null;
                var provider = WTHelperProvDataFromStateData(data.hWVTStateData);
                if (provider == IntPtr.Zero) return null;
                var signer = WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
                if (signer == IntPtr.Zero) return null;
                var sgnr = Marshal.PtrToStructure<CryptProviderSgnr>(signer);
                if (sgnr.csCertChain == 0 || sgnr.pasCertChain == IntPtr.Zero) return null;
                // CRYPT_PROVIDER_CERT starts with a DWORD, then the PCCERT_CONTEXT, pointer-aligned.
                var context = Marshal.ReadIntPtr(sgnr.pasCertChain, IntPtr.Size);
                if (context == IntPtr.Zero) return null;
                using var certificate = new X509Certificate2(context);
                return certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
            }
            finally
            {
                data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
                _ = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            }
        }
        finally
        {
            if (filePtr != IntPtr.Zero) Marshal.FreeHGlobal(filePtr);
            Marshal.FreeHGlobal(pathPtr);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    // The leading fields of CRYPT_PROVIDER_SGNR; FILETIME is two DWORDs, so it stays 4-byte aligned.
    [StructLayout(LayoutKind.Sequential)]
    private struct CryptProviderSgnr
    {
        public uint cbStruct;
        public uint sftVerifyAsOfLow;
        public uint sftVerifyAsOfHigh;
        public uint csCertChain;
        public IntPtr pasCertChain;
    }

    [LibraryImport("wintrust.dll")]
    private static partial int WinVerifyTrust(IntPtr hwnd, ref Guid actionId, ref WintrustData data);

    [LibraryImport("wintrust.dll")]
    private static partial IntPtr WTHelperProvDataFromStateData(IntPtr stateData);

    [LibraryImport("wintrust.dll")]
    private static partial IntPtr WTHelperGetProvSignerFromChain(IntPtr providerData, uint signerIndex, int counterSigner, uint counterSignerIndex);
}
