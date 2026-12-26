using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ImpressoraIA
{
    public static class PrinterManager
    {
        private const int PRINTER_ENUM_LOCAL = 0x00000002;
        private const int PRINTER_ENUM_CONNECTIONS = 0x00000004;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PRINTER_INFO_2
        {
            public string pServerName;
            public string pPrinterName;
            public string pShareName;
            public string pPortName;
            public string pDriverName;
            public string pComment;
            public string pLocation;
            public IntPtr pDevMode;
            public string pSepFile;
            public string pPrintProcessor;
            public string pDatatype;
            public string pParameters;
            public IntPtr pSecurityDescriptor;
            public uint Attributes;
            public uint Priority;
            public uint DefaultPriority;
            public uint StartTime;
            public uint UntilTime;
            public uint Status;
            public uint cJobs;
            public uint AveragePPM;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private class DOCINFOA
        {
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pDocName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pOutputFile;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pDataType;
        }

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool EnumPrinters(
            uint flags,
            string name,
            uint level,
            IntPtr pPrinterEnum,
            uint cbBuf,
            ref uint pcbNeeded,
            ref uint pcReturned);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetDefaultPrinter(StringBuilder pszBuffer, ref int pcchBuffer);

        [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool OpenPrinter(string szPrinter, out IntPtr hPrinter, IntPtr pd);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool ClosePrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool StartDocPrinter(IntPtr hPrinter, int level, [In] DOCINFOA di);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool EndDocPrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool StartPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool EndPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool WritePrinter(IntPtr hPrinter, IntPtr pBytes, int dwCount, out int dwWritten);

        public static string GetDefaultPrinterName()
        {
            try
            {
                int size = 512;
                var sb = new StringBuilder(size);
                if (GetDefaultPrinter(sb, ref size))
                    return sb.ToString();
            }
            catch
            {
            }
            return "";
        }

        public static List<Dictionary<string, object>> ListWindowsPrinters(string virtualPrinterName)
        {
            var results = new List<Dictionary<string, object>>();
            string defaultPrinter = GetDefaultPrinterName();
            string vNameLower = (virtualPrinterName ?? "Impressora IA").Trim().ToLowerInvariant();

            uint cbNeeded = 0;
            uint cReturned = 0;
            uint flags = PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS;

            EnumPrinters(flags, null, 2, IntPtr.Zero, 0, ref cbNeeded, ref cReturned);
            if (cbNeeded == 0) return results;

            IntPtr buffer = Marshal.AllocHGlobal((int)cbNeeded);
            try
            {
                if (EnumPrinters(flags, null, 2, buffer, cbNeeded, ref cbNeeded, ref cReturned))
                {
                    int structSize = Marshal.SizeOf(typeof(PRINTER_INFO_2));
                    long ptr = buffer.ToInt64();
                    for (uint i = 0; i < cReturned; i++)
                    {
                        var info = (PRINTER_INFO_2)Marshal.PtrToStructure(new IntPtr(ptr), typeof(PRINTER_INFO_2));
                        ptr += structSize;

                        string name = info.pPrinterName ?? "";
                        string driver = info.pDriverName ?? "";
                        string port = info.pPortName ?? "";
                        bool isVirtual =
                            name.Trim().ToLowerInvariant() == vNameLower ||
                            port.IndexOf("IAPrintPort", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            port.StartsWith("127.0.0.1", StringComparison.OrdinalIgnoreCase);

                        results.Add(new Dictionary<string, object>
                        {
                            { "name", name },
                            { "driver", driver },
                            { "port", port },
                            { "status_code", (int)info.Status },
                            { "is_default", string.Equals(name, defaultPrinter, StringComparison.OrdinalIgnoreCase) },
                            { "is_virtual", isVirtual }
                        });
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            results.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                int vCmp = ((bool)a["is_virtual"]).CompareTo((bool)b["is_virtual"]);
                if (vCmp != 0) return vCmp;
                return string.Compare((string)a["name"], (string)b["name"], StringComparison.OrdinalIgnoreCase);
            });

            return results;
        }

        public static Dictionary<string, object> GetVirtualPrinterStatus(string virtualPrinterName, int expectedPort)
        {
            var printers = ListWindowsPrinters(virtualPrinterName);
            string vLower = (virtualPrinterName ?? "Impressora IA").Trim().ToLowerInvariant();
            foreach (var p in printers)
            {
                string name = ((string)p["name"]).Trim().ToLowerInvariant();
                if (name == vLower)
                {
                    return new Dictionary<string, object>
                    {
                        { "installed", true },
                        { "name", p["name"] },
                        { "driver", p["driver"] },
                        { "port", p["port"] },
                        { "expected_port", expectedPort }
                    };
                }
            }
            return new Dictionary<string, object>
            {
                { "installed", false },
                { "name", virtualPrinterName },
                { "driver", null },
                { "port", null },
                { "expected_port", expectedPort }
            };
        }

        public static void SendRawToPrinter(string printerName, byte[] data, string jobTitle)
        {
            if (string.IsNullOrWhiteSpace(printerName))
                throw new ArgumentException("Nenhuma impressora de destino selecionada nas configurações.");
            if (data == null || data.Length == 0)
                throw new ArgumentException("Dados de impressão vazios.");

            IntPtr hPrinter;
            if (!OpenPrinter(printerName, out hPrinter, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException(string.Format("Não foi possível abrir a impressora '{0}' (erro Win32 {1}).", printerName, err));
            }

            try
            {
                var docInfo = new DOCINFOA
                {
                    pDocName = string.IsNullOrWhiteSpace(jobTitle) ? "Impressora IA" : jobTitle,
                    pDataType = "RAW"
                };

                if (!StartDocPrinter(hPrinter, 1, docInfo))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException(string.Format("StartDocPrinter falhou (erro Win32 {0}).", err));
                }

                try
                {
                    if (!StartPagePrinter(hPrinter))
                    {
                        int err = Marshal.GetLastWin32Error();
                        throw new InvalidOperationException(string.Format("StartPagePrinter falhou (erro Win32 {0}).", err));
                    }

                    IntPtr unmanaged = Marshal.AllocCoTaskMem(data.Length);
                    try
                    {
                        Marshal.Copy(data, 0, unmanaged, data.Length);
                        int written;
                        if (!WritePrinter(hPrinter, unmanaged, data.Length, out written))
                        {
                            int err = Marshal.GetLastWin32Error();
                            throw new InvalidOperationException(string.Format("WritePrinter falhou (erro Win32 {0}).", err));
                        }
                        Logger.Info(string.Format("Enviados {0} bytes RAW para '{1}'", written, printerName));
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(unmanaged);
                        EndPagePrinter(hPrinter);
                    }
                }
                finally
                {
                    EndDocPrinter(hPrinter);
                }
            }
            finally
            {
                ClosePrinter(hPrinter);
            }
        }

        public static bool TriggerInstallVirtualPrinter(string virtualPrinterName, int port)
        {
            string scriptPath = Path.Combine(AppPaths.ScriptsDir, "install_virtual_printer.ps1");
            if (!File.Exists(scriptPath))
                throw new FileNotFoundException("Script de instalação não encontrado: " + scriptPath);

            string safeName = (virtualPrinterName ?? "Impressora IA").Replace("\"", "");
            string args = string.Format("-NoProfile -ExecutionPolicy Bypass -File \"{0}\" -PrinterName \"{1}\" -PortNumber {2}", scriptPath, safeName, port);
            return RunElevated("powershell.exe", args);
        }

        public static bool TriggerUninstallVirtualPrinter(string virtualPrinterName, int port)
        {
            string scriptPath = Path.Combine(AppPaths.ScriptsDir, "uninstall_virtual_printer.ps1");
            if (!File.Exists(scriptPath))
                throw new FileNotFoundException("Script de desinstalação não encontrado: " + scriptPath);

            string safeName = (virtualPrinterName ?? "Impressora IA").Replace("\"", "");
            string args = string.Format("-NoProfile -ExecutionPolicy Bypass -File \"{0}\" -PrinterName \"{1}\" -PortNumber {2}", scriptPath, safeName, port);
            return RunElevated("powershell.exe", args);
        }

        private static bool RunElevated(string fileName, string arguments)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
