using System;
using System.Diagnostics;
using System.IO;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Desktop requests that have an explicit equivalent in the mobile host.</summary>
public static class HostedDesktopApi
{
    internal static bool Rewrite(ModuleDefinition module, Instruction instruction, MethodReference method)
    {
        if (instruction.OpCode != OpCodes.Call || method.HasThis || method.ExplicitThis || method is GenericInstanceMethod
            || method.DeclaringType.Scope is not AssemblyNameReference { PublicKeyToken.Length: 8 } scope)
            return false;

        string? redirect = null;
        if (scope.Name == "System.Windows.Forms" && BitConverter.ToString(scope.PublicKeyToken) == "B7-7A-5C-56-19-34-E0-89")
        {
            // Plain text and Unicode text have a constant Int32 argument in
            // compiled callers. Do not consume RTF, HTML, or dynamic formats.
            bool textFormat = method.Parameters.Count > 0
                && method.Parameters[^1].ParameterType is { FullName: "System.Windows.Forms.TextDataFormat" } format
                && format.Scope == scope && instruction.Previous?.OpCode.Code is Code.Ldc_I4_0 or Code.Ldc_I4_1;
            redirect = (method.DeclaringType.FullName, method.Name, method.Parameters.Count, method.ReturnType.MetadataType) switch
            {
                ("System.Windows.Forms.Clipboard", "GetText", 0, MetadataType.String) => nameof(ReadText),
                ("System.Windows.Forms.Clipboard", "ContainsText", 0, MetadataType.Boolean) => nameof(HasText),
                ("System.Windows.Forms.Clipboard", "SetText", 1, MetadataType.Void)
                    when method.Parameters[0].ParameterType.MetadataType == MetadataType.String => nameof(WriteText),
                ("System.Windows.Forms.Clipboard", "GetText", 1, MetadataType.String)
                    when textFormat => nameof(ReadPlain),
                ("System.Windows.Forms.Clipboard", "ContainsText", 1, MetadataType.Boolean)
                    when textFormat => nameof(HasPlain),
                ("System.Windows.Forms.Clipboard", "SetText", 2, MetadataType.Void)
                    when textFormat && method.Parameters[0].ParameterType.MetadataType == MetadataType.String => nameof(WritePlain),
                ("System.Windows.Forms.Application", "get_StartupPath", 0, MetadataType.String) => nameof(GameFolder),
                ("System.Windows.Forms.Application", "get_ExecutablePath", 0, MetadataType.String) => nameof(GameEntry),
                _ => null
            };
        }
        if (method.Name == "GetFolderPath" && method.DeclaringType.FullName == "System.Environment"
            && method.Parameters.Count is 1 or 2
            && method.Parameters[0].ParameterType.FullName == "System.Environment/SpecialFolder"
            && method.ReturnType.MetadataType == MetadataType.String
            && scope.Name is "System.Runtime" or "mscorlib" or "netstandard" or "System.Private.CoreLib")
        {
            if (method.Parameters.Count == 1) redirect = nameof(Folder);
            else if (method.Parameters[1].ParameterType.FullName == "System.Environment/SpecialFolderOption")
                redirect = nameof(FolderWithOption);
        }

        // Only redirect fire-and-forget links. Never pretend we returned a
        // working desktop process to code that consumes a handle or exit code.
        if (method.Name == "Start" && method.Parameters.Count == 1 && method.DeclaringType.FullName == "System.Diagnostics.Process"
            && scope.Name is "System.Diagnostics.Process" or "System" or "netstandard"
            && method.ReturnType.FullName == "System.Diagnostics.Process"
            && instruction.Next?.OpCode == OpCodes.Pop)
        {
            redirect = method.Parameters[0].ParameterType.FullName switch
            {
                "System.Diagnostics.ProcessStartInfo" => nameof(OpenLink),
                "System.String" => nameof(OpenAddress),
                _ => null
            };
        }
        if (redirect == null)
            return false;
        instruction.Operand = module.ImportReference(typeof(HostedDesktopApi).GetMethod(redirect)!);
        return true;
    }

    private static T Require<T>(string name) where T : Delegate =>
        AppContext.GetData("StarDuo." + name) as T ?? throw new PlatformNotSupportedException(name);

    /// <summary>Check for text without reading it.</summary>
    public static bool HasText() => Require<Func<bool>>(nameof(HasText))();

    /// <summary>Read plain text using the host's active pasteboard.</summary>
    public static string ReadText() => Require<Func<string>>(nameof(ReadText))();

    /// <summary>Write plain text, preserving the WinForms empty-string check.</summary>
    public static void WriteText(string text)
    {
        if (string.IsNullOrEmpty(text)) throw new ArgumentNullException(nameof(text));
        Require<Action<string>>(nameof(WriteText))(text);
    }

    // Keep the original stack shape even if another branch enters this call.
    private static void CheckFormat(int format)
    {
        if (format is not (0 or 1)) throw new PlatformNotSupportedException("Only plain clipboard text is available.");
    }

    /// <summary>Read a supported WinForms text format using the host.</summary>
    public static string ReadPlain(int format) { CheckFormat(format); return ReadText(); }

    /// <summary>Test for plain text without fetching clipboard data.</summary>
    public static bool HasPlain(int format) { CheckFormat(format); return HasText(); }

    /// <summary>Write plain or Unicode text without loading Windows Forms.</summary>
    public static void WritePlain(string text, int format) { CheckFormat(format); WriteText(text); }

    /// <summary>The active game directory is distinct from the iOS launcher bundle.</summary>
    public static string GameFolder() => AppContext.GetData("StarDuo.ModDocuments") is string root
        && Path.IsPathFullyQualified(root) ? Path.Combine(root, "Game") : throw new PlatformNotSupportedException();

    /// <summary>Managed game entry used to locate adjacent PC content.</summary>
    public static string GameEntry() => Path.Combine(GameFolder(), "Stardew Valley.dll");

    /// <summary>Keep exports within the active profile, including disposable test profiles.</summary>
    public static string Folder(Environment.SpecialFolder folder) =>
        FolderWithOption(folder, Environment.SpecialFolderOption.None);

    /// <summary>A path query that explicitly skips verification must not create a directory.</summary>
    public static string FolderWithOption(Environment.SpecialFolder folder, Environment.SpecialFolderOption option)
    {
        // Use the same isolated AppData root as the game and SMAPI. In particular
        // Custom Farm Loader reads the save file to draw each save-slot icon.
        // Do not change normal iOS profiles or the process-wide folder provider.
        if (folder == Environment.SpecialFolder.ApplicationData
            && option is Environment.SpecialFolderOption.None or Environment.SpecialFolderOption.Create or Environment.SpecialFolderOption.DoNotVerify
            && AppContext.GetData("StarDuo.IsolatedAppData") is string profile
            && Path.IsPathFullyQualified(profile))
            return option == Environment.SpecialFolderOption.Create ? Directory.CreateDirectory(profile).FullName : profile;

        if (option is Environment.SpecialFolderOption.None or Environment.SpecialFolderOption.Create or Environment.SpecialFolderOption.DoNotVerify
            && folder is Environment.SpecialFolder.MyDocuments or Environment.SpecialFolder.Desktop
                or Environment.SpecialFolder.DesktopDirectory or Environment.SpecialFolder.MyPictures
            && AppContext.GetData("StarDuo.ModDocuments") is string root
            && Path.IsPathFullyQualified(root))
        {
            if (folder == Environment.SpecialFolder.MyDocuments) return root;
            string path = Path.Combine(root, "ModExports");
            if (folder == Environment.SpecialFolder.MyPictures) path = Path.Combine(path, "Pictures");
            return option == Environment.SpecialFolderOption.DoNotVerify ? path : Directory.CreateDirectory(path).FullName;
        }
        return Environment.GetFolderPath(folder, option);
    }

    /// <summary>Support the shell-style web help links used by desktop guidebooks.</summary>
    public static Process? OpenLink(ProcessStartInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (!info.UseShellExecute || info.Arguments.Length != 0 || info.ArgumentList.Count != 0
            || (info.Verb.Length != 0 && !info.Verb.Equals("open", StringComparison.OrdinalIgnoreCase))
            || info.RedirectStandardInput || info.RedirectStandardOutput || info.RedirectStandardError)
            throw new PlatformNotSupportedException("Desktop process execution is unavailable on iOS.");
        return OpenAddress(info.FileName);
    }

    /// <summary>Pass web addresses to the host for confirmation. No command execution.</summary>
    public static Process? OpenAddress(string address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length > 4096 || address.Contains('\\')
            || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString()
            || !string.IsNullOrEmpty(uri.UserInfo) || uri.Scheme is not ("https" or "http")
            || string.IsNullOrEmpty(uri.Host) || uri.IsLoopback
            || AppContext.GetData("StarDuo.RequestModLink") is not Action<string> request)
            throw new PlatformNotSupportedException("Only web links with user confirmation are available on iOS.");
        request(uri.AbsoluteUri);
        return null;
    }
}
