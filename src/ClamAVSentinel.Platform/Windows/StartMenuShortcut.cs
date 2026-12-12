using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ClamAVSentinel.Platform.Windows;

/// <summary>Estado de un acceso directo leído del disco.</summary>
public sealed record ShortcutInfo(string? TargetPath, string? AppUserModelId);

/// <summary>
/// Acceso directo del menú Inicio con la propiedad System.AppUserModel.ID: sin instalador, es lo que registra el
/// AUMID ante Windows para que los toasts se muestren (y para que un clic con la app cerrada la abra).
/// COM directo (IShellLinkW + IPersistFile + IPropertyStore), sin PowerShell ni WScript.
/// </summary>
[SupportedOSPlatform("windows")]
public static class StartMenuShortcut
{
    /// <summary>Ruta por defecto: <c>%APPDATA%\Microsoft\Windows\Start Menu\Programs\&lt;nombre&gt;.lnk</c>.</summary>
    public static string DefaultPath(string displayName) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), displayName + ".lnk");

    /// <summary>Decide si hay que (re)escribir el acceso directo: falta, apunta a otro ejecutable o tiene otro AUMID.</summary>
    public static bool NeedsUpdate(ShortcutInfo? existing, string exePath, string appUserModelId)
    {
        if (existing?.TargetPath is null)
        {
            return true;
        }
        return !string.Equals(Path.GetFullPath(existing.TargetPath), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(existing.AppUserModelId, appUserModelId, StringComparison.Ordinal);
    }

    /// <summary>
    /// Crea o corrige el acceso directo. Devuelve true si lo escribió, false si ya estaba bien. Lanza si COM falla
    /// (quien llama lo trata como "sin notificaciones").
    /// </summary>
    public static bool Ensure(string shortcutPath, string exePath, string appUserModelId)
    {
        var existing = File.Exists(shortcutPath) ? TryRead(shortcutPath) : null;
        if (!NeedsUpdate(existing, exePath, appUserModelId))
        {
            return false;
        }
        Write(shortcutPath, exePath, appUserModelId);
        return true;
    }

    /// <summary>Lee destino y AUMID; null si el archivo no existe o no es un acceso directo válido.</summary>
    public static ShortcutInfo? TryRead(string shortcutPath)
    {
        if (!File.Exists(shortcutPath))
        {
            return null;
        }
        var link = (IShellLinkW)new CShellLink();
        try
        {
            ((IPersistFile)link).Load(shortcutPath, StgmRead);
            var buffer = new char[MaxPath];
            link.GetPath(buffer, buffer.Length, IntPtr.Zero, 0);
            var target = new string(buffer, 0, Array.IndexOf(buffer, '\0') is var n and >= 0 ? n : buffer.Length);

            var store = (IPropertyStore)link;
            var key = AppUserModelIdKey;
            store.GetValue(ref key, out var value);
            try
            {
                var aumid = value.Vt == VtLpwstr && value.Pointer != IntPtr.Zero ? Marshal.PtrToStringUni(value.Pointer) : null;
                return new ShortcutInfo(target.Length == 0 ? null : target, aumid);
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    private static void Write(string shortcutPath, string exePath, string appUserModelId)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);
        var link = (IShellLinkW)new CShellLink();
        try
        {
            link.SetPath(exePath);
            link.SetArguments(string.Empty);
            link.SetWorkingDirectory(Path.GetDirectoryName(exePath) ?? string.Empty);
            link.SetIconLocation(exePath, 0);

            var store = (IPropertyStore)link;
            var key = AppUserModelIdKey;
            var value = new PropVariant { Vt = VtLpwstr, Pointer = Marshal.StringToCoTaskMemUni(appUserModelId) };
            try
            {
                store.SetValue(ref key, ref value);
                store.Commit();
            }
            finally
            {
                PropVariantClear(ref value);
            }

            ((IPersistFile)link).Save(shortcutPath, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    private const int MaxPath = 32768;
    private const int StgmRead = 0;
    private const ushort VtLpwstr = 31;

    /// <summary>PKEY_AppUserModel_ID = {9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3}, 5.</summary>
    private static readonly PropertyKey AppUserModelIdKey = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct PropertyKey(Guid formatId, uint propertyId)
    {
        public readonly Guid FormatId = formatId;
        public readonly uint PropertyId = propertyId;
    }

    /// <summary>
    /// PROPVARIANT reducido a lo que se usa aquí (VT_LPWSTR). Tamaño real: 24 bytes en x64 y 16 en x86 (cabecera de
    /// 8 + unión de dos punteros); con un tamaño menor, GetValue escribe fuera de la estructura y el valor se pierde.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Vt;
        private ushort reserved1;
        private ushort reserved2;
        private ushort reserved3;
        public IntPtr Pointer;
        private IntPtr extra;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    [ClassInterface(ClassInterfaceType.None)]
    private class CShellLink;

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, int dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint cProps);
        void GetAt(uint iProp, out PropertyKey pkey);
        void GetValue(ref PropertyKey key, out PropVariant pv);
        void SetValue(ref PropertyKey key, ref PropVariant propvar);
        void Commit();
    }
}
