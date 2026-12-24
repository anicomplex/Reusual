using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Reusual.Core
{
    public sealed class SignatureInfo
    {
        public bool Valid { get; set; }
        public string Status { get; set; }
        public string Subject { get; set; }

        public bool SignedBy(string organization)
            => Valid && (Subject ?? "").IndexOf(organization, StringComparison.OrdinalIgnoreCase) >= 0;

        public override string ToString() => $"{Status} · {Subject}";
    }

    /// <summary>Authenticode 签名校验（WinVerifyTrust），用于运行安装包前的安全检查。</summary>
    public static class Signature
    {
        private static readonly Guid WintrustActionGenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_DATA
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

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, IntPtr pWVTData);

        public static SignatureInfo Verify(string path)
        {
            var info = new SignatureInfo { Status = "未知", Subject = "" };
            try
            {
                var cert = X509Certificate.CreateFromSignedFile(path);
                info.Subject = cert.Subject;
            }
            catch
            {
                info.Status = "未签名";
                return info;
            }

            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)),
                pcwszFilePath = path,
            };
            IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)));
            IntPtr pData = IntPtr.Zero;
            try
            {
                Marshal.StructureToPtr(fileInfo, pFile, false);
                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA)),
                    dwUIChoice = 2,            // WTD_UI_NONE
                    fdwRevocationChecks = 0,   // WTD_REVOKE_NONE
                    dwUnionChoice = 1,         // WTD_CHOICE_FILE
                    pFile = pFile,
                    dwStateAction = 0,
                    dwProvFlags = 0x00000080,  // WTD_REVOCATION_CHECK_NONE
                };
                pData = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINTRUST_DATA)));
                Marshal.StructureToPtr(data, pData, false);
                int hr = WinVerifyTrust(IntPtr.Zero, WintrustActionGenericVerifyV2, pData);
                info.Valid = hr == 0;
                info.Status = hr == 0 ? "Valid" : DescribeHr(hr);
            }
            catch (Exception ex)
            {
                info.Status = "校验失败：" + ex.Message;
            }
            finally
            {
                Marshal.FreeHGlobal(pFile);
                if (pData != IntPtr.Zero) Marshal.FreeHGlobal(pData);
            }
            return info;
        }

        private static string DescribeHr(int hr)
        {
            switch ((uint)hr)
            {
                case 0x800B0100: return "未签名";
                case 0x80096010: return "签名已被篡改";
                case 0x800B0109: return "证书链不受信任";
                case 0x800B0101: return "证书已过期";
                case 0x800B010C: return "证书已吊销";
                case 0x800B0111: return "发布者被明确不信任";
                default: return $"无效（0x{hr:X8}）";
            }
        }
    }
}
