using System.IO;
using System.Runtime.InteropServices;

namespace VerboEmTela.Windows.Application;

public static class StartupShortcut
{
    public static string Prepare(string directory, string executable, string configuration, bool withVoice = false)
    {
        var target = Path.GetFullPath(executable);
        var configPath = Path.GetFullPath(configuration);
        if (!File.Exists(target) || !File.Exists(configPath))
        {
            throw new FileNotFoundException("O executável e a configuração devem existir antes de preparar o atalho.");
        }

        var outputDirectory = Path.GetFullPath(directory);
        var shortcutPath = Path.Combine(outputDirectory, "VerboEmTela.lnk");
        Directory.CreateDirectory(outputDirectory);
        if (File.Exists(shortcutPath))
        {
            throw new IOException("Já existe um atalho VerboEmTela.lnk na pasta escolhida.");
        }

        var pending = Path.Combine(outputDirectory, $"VerboEmTela-{Guid.NewGuid():N}.lnk");
        try
        {
            Save(pending, target, configPath, withVoice);
            File.Move(pending, shortcutPath);
            return shortcutPath;
        }
        finally
        {
            File.Delete(pending);
        }
    }

    private static void Save(string path, string target, string configPath, bool withVoice)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("O Windows Script Host não está disponível.");
        var shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("Não foi possível abrir o Windows Script Host.");
        try
        {
            dynamic shortcut = ((dynamic)shell).CreateShortcut(path);
            try
            {
                shortcut.TargetPath = target;
                var mode = withVoice ? "--startup-voice" : "--startup-monitor";
                shortcut.Arguments = $"{mode} \"{configPath}\"";
                shortcut.WorkingDirectory = Path.GetDirectoryName(target);
                shortcut.Description = withVoice ? "VerboEmTela — operação com voz" : "VerboEmTela — diagnóstico silencioso";
                shortcut.Save();
            }
            finally
            {
                Marshal.FinalReleaseComObject((object)shortcut);
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }
}
