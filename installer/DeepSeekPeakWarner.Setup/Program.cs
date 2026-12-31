using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeepSeekPeakWarner.Setup;

internal static class Program
{
    public const string AppName = "DeepSeek Peak Warner";
    public const string Publisher = "JDKoll1982";

    public static string AppVersion { get; } = ReadVersion();

    private static string ReadVersion()
    {
        Assembly assembly = typeof(Program).Assembly;
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            int metadataSeparator = informational.IndexOf('+');
            return metadataSeparator >= 0 ? informational[..metadataSeparator] : informational;
        }

        Version? version = assembly.GetName().Version;
        return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }

    private const string PayloadResourceName = "DeepSeekPeakWarner.payload.zip";
    private const string UninstallResourceName = "DeepSeekPeakWarner.Uninstall.ps1";
    private const string UninstallRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DeepSeekPeakWarner";

    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        bool silent = HasArgument(args, "/silent", "--silent", "/s");
        bool desktopShortcut = HasArgument(args, "/desktop", "--desktop", "/desktopshortcut");
        bool launch = HasArgument(args, "/launch", "--launch");

        if (silent)
        {
            try
            {
                Install(desktopShortcut, progress: null);
                if (launch)
                {
                    LaunchInstalledApp();
                }

                return 0;
            }
            catch (Exception ex)
            {
                WriteErrorLog(ex);
                return 1;
            }
        }

        Application.Run(new SetupForm());
        return 0;
    }

    internal static void Install(bool createDesktopShortcut, IProgress<string>? progress)
    {
        string installDir = GetInstallDirectory();
        string exePath = GetExePath();

        progress?.Report("Stopping any running DeepSeek Peak Warner...");
        StopInstalledProcesses(installDir);

        progress?.Report("Extracting application files...");
        if (Directory.Exists(installDir))
        {
            Directory.Delete(installDir, recursive: true);
        }

        Directory.CreateDirectory(installDir);
        using (Stream payload = OpenResource(PayloadResourceName))
        {
            ExtractZip(payload, installDir);
        }

        if (!File.Exists(exePath))
        {
            throw new InvalidOperationException("The installer payload does not contain DeepSeekPeakWarner.exe.");
        }

        progress?.Report("Writing uninstaller...");
        string uninstallPath = Path.Combine(installDir, "Uninstall.ps1");
        using (Stream uninstall = OpenResource(UninstallResourceName))
        using (var reader = new StreamReader(uninstall, Encoding.UTF8))
        {
            File.WriteAllText(uninstallPath, reader.ReadToEnd(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }

        progress?.Report("Creating Start Menu shortcut...");
        string startMenuPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            "DeepSeek Peak Warner.lnk");
        CreateShortcut(startMenuPath, exePath, installDir, AppName);

        if (createDesktopShortcut)
        {
            progress?.Report("Creating desktop shortcut...");
            string desktopPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "DeepSeek Peak Warner.lnk");
            CreateShortcut(desktopPath, exePath, installDir, AppName);
        }

        progress?.Report("Registering uninstaller...");
        RegisterUninstall(installDir, exePath, uninstallPath);
        progress?.Report("Installation complete.");
    }

    internal static void LaunchInstalledApp()
    {
        string exePath = GetExePath();
        if (!File.Exists(exePath))
        {
            throw new InvalidOperationException("DeepSeek Peak Warner is not installed.");
        }

        Process.Start(new ProcessStartInfo(exePath)
        {
            UseShellExecute = true,
            WorkingDirectory = GetInstallDirectory(),
        });
    }

    private static string GetInstallDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DeepSeekPeakWarner");

    private static string GetExePath() => Path.Combine(GetInstallDirectory(), "DeepSeekPeakWarner.exe");

    private static bool HasArgument(string[] args, params string[] candidates) =>
        args.Any(arg => candidates.Any(candidate => string.Equals(arg, candidate, StringComparison.OrdinalIgnoreCase)));

    private static Stream OpenResource(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
        ?? throw new InvalidOperationException($"Missing installer resource: {name}");

    private static void ExtractZip(Stream zipStream, string destinationDirectory)
    {
        string root = Path.GetFullPath(destinationDirectory);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string targetPath = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!targetPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Invalid payload entry: {entry.FullName}");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }

    private static void StopInstalledProcesses(string installDir)
    {
        foreach (Process process in Process.GetProcessesByName("DeepSeekPeakWarner"))
        {
            try
            {
                string? path = process.MainModule?.FileName;
                if (path is not null && path.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
                {
                    process.Kill();
                    process.WaitForExit(5000);
                }
            }
            catch
            {
                // A process that cannot be inspected is left alone; file extraction reports any real conflict.
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory, string description)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);

        const string script =
            "$shell = New-Object -ComObject WScript.Shell; " +
            "$shortcut = $shell.CreateShortcut($env:DPW_SHORTCUT); " +
            "$shortcut.TargetPath = $env:DPW_TARGET; " +
            "$shortcut.WorkingDirectory = $env:DPW_WORKDIR; " +
            "$shortcut.IconLocation = \"$env:DPW_TARGET,0\"; " +
            "$shortcut.Description = $env:DPW_DESCRIPTION; " +
            "$shortcut.Save()";

        var startInfo = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        startInfo.Environment["DPW_SHORTCUT"] = shortcutPath;
        startInfo.Environment["DPW_TARGET"] = targetPath;
        startInfo.Environment["DPW_WORKDIR"] = workingDirectory;
        startInfo.Environment["DPW_DESCRIPTION"] = description;

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start PowerShell to create shortcuts.");
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Shortcut creation failed: {error.Trim()}");
        }
    }

    private static void RegisterUninstall(string installDir, string exePath, string uninstallScriptPath)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallRegistryKey)
            ?? throw new InvalidOperationException("Could not create the uninstall registry key.");

        string uninstallCommand = $"powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{uninstallScriptPath}\"";
        long totalBytes = Directory.EnumerateFiles(installDir, "*", SearchOption.AllDirectories)
            .Sum(file => new FileInfo(file).Length);

        key.SetValue("DisplayName", AppName);
        key.SetValue("DisplayVersion", AppVersion);
        key.SetValue("Publisher", Publisher);
        key.SetValue("InstallLocation", installDir);
        key.SetValue("DisplayIcon", $"{exePath},0");
        key.SetValue("UninstallString", uninstallCommand);
        key.SetValue("QuietUninstallString", $"{uninstallCommand} -Quiet");
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        key.SetValue("EstimatedSize", (int)Math.Max(1, totalBytes / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    private static void WriteErrorLog(Exception exception)
    {
        try
        {
            File.WriteAllText(
                Path.Combine(Path.GetTempPath(), "DeepSeekPeakWarnerSetup.error.log"),
                $"{DateTime.Now:O}{Environment.NewLine}{exception}");
        }
        catch
        {
            // There is nothing else a silent installer can do.
        }
    }
}

internal sealed class SetupForm : Form
{
    private readonly CheckBox _desktopShortcut = new()
    {
        Text = "Create a desktop shortcut",
        AutoSize = true,
        Location = new Point(26, 166),
    };

    private readonly CheckBox _launchApp = new()
    {
        Text = "Launch DeepSeek Peak Warner after installation",
        AutoSize = true,
        Checked = true,
        Location = new Point(26, 194),
    };

    private readonly Button _installButton = new()
    {
        Text = "Install",
        Size = new Size(100, 32),
        Location = new Point(300, 282),
    };

    private readonly Button _cancelButton = new()
    {
        Text = "Cancel",
        Size = new Size(100, 32),
        Location = new Point(406, 282),
        DialogResult = DialogResult.Cancel,
    };

    private readonly Label _statusLabel = new()
    {
        Text = "Ready to install.",
        AutoSize = false,
        Size = new Size(492, 20),
        Location = new Point(26, 252),
    };

    private readonly ProgressBar _progressBar = new()
    {
        Style = ProgressBarStyle.Marquee,
        Visible = false,
        Size = new Size(492, 16),
        Location = new Point(26, 228),
    };

    public SetupForm()
    {
        Text = $"{Program.AppName} Setup";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(540, 326);

        try
        {
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        }
        catch
        {
            // Keep the default form icon if the executable icon cannot be loaded.
        }

        var title = new Label
        {
            Text = $"Install {Program.AppName} {Program.AppVersion}",
            Font = new Font("Segoe UI", 15f, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(24, 22),
        };

        var description = new Label
        {
            Text = "Per-user installation. Administrator rights are not required.\n\n" +
                "Installs to %LOCALAPPDATA%\\Programs\\DeepSeekPeakWarner, adds a Start Menu shortcut and registers an uninstaller. " +
                "Your settings in %LOCALAPPDATA%\\DeepSeekPeakWarner are preserved on upgrade and uninstall.",
            AutoSize = false,
            Size = new Size(492, 92),
            Location = new Point(26, 64),
        };

        _installButton.Click += OnInstallClicked;
        AcceptButton = _installButton;
        CancelButton = _cancelButton;

        Controls.AddRange(
        [
            title,
            description,
            _desktopShortcut,
            _launchApp,
            _progressBar,
            _statusLabel,
            _installButton,
            _cancelButton,
        ]);
    }

    private async void OnInstallClicked(object? sender, EventArgs e)
    {
        _installButton.Enabled = false;
        _cancelButton.Enabled = false;
        _desktopShortcut.Enabled = false;
        _launchApp.Enabled = false;
        _progressBar.Visible = true;

        var progress = new Progress<string>(message => _statusLabel.Text = message);
        bool createDesktopShortcut = _desktopShortcut.Checked;
        bool launchApp = _launchApp.Checked;

        try
        {
            await Task.Run(() => Program.Install(createDesktopShortcut, progress));
            _progressBar.Visible = false;
            _statusLabel.Text = "Installation complete.";

            if (launchApp)
            {
                Program.LaunchInstalledApp();
            }

            MessageBox.Show(
                this,
                $"{Program.AppName} {Program.AppVersion} has been installed.\n\n" +
                "Start Menu: DeepSeek Peak Warner\n" +
                "Uninstall: Settings > Apps > Installed apps",
                "Installation complete",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            _progressBar.Visible = false;
            _statusLabel.Text = "Installation failed.";
            _installButton.Enabled = true;
            _cancelButton.Enabled = true;
            _desktopShortcut.Enabled = true;
            _launchApp.Enabled = true;
            MessageBox.Show(this, ex.Message, "Installation failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
