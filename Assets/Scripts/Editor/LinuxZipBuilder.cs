using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Tools > MvLO > Build Linux Zip: builds the game for Linux (x86_64, Mono) with the scenes enabled in the
/// build settings, then zips the build folder (Builds/NSMB-MarioVsLuigi-Linux.zip).
/// Requires the "Linux Build Support (Mono)" module.
/// </summary>
public static class LinuxZipBuilder {

    private const string BuildRoot = "Builds";
    private const string FolderName = "NSMB-MarioVsLuigi-Linux";

    [MenuItem("Tools/MvLO/Build Windows Zip")]
    public static void BuildWindowsZip() {
        BuildZip(BuildTarget.StandaloneWindows64, "NSMB-MarioVsLuigi-Windows", PlayerSettings.productName + ".exe");
    }

    [MenuItem("Tools/MvLO/Build Linux Zip")]
    public static void BuildLinuxZip() {
        BuildZip(BuildTarget.StandaloneLinux64, FolderName, PlayerSettings.productName + ".x86_64");
    }

    private static void BuildZip(BuildTarget target, string folderName, string exeName) {
        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, target)) {
            EditorUtility.DisplayDialog("Build Linux",
                "Le module \"Linux Build Support (Mono)\" n'est pas installe pour cette version de Unity.\n\n" +
                "Installe-le, redemarre Unity, puis relance Tools > MvLO > Build Linux Zip.", "OK");
            return;
        }

        string[] scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
        if (scenes.Length == 0) {
            Debug.LogError("[BuildLinux] No scene enabled in the build settings.");
            return;
        }

        string projectRoot = Path.GetDirectoryName(Application.dataPath);
        string buildFolder = Path.Combine(projectRoot, BuildRoot, folderName);
        string zipPath = Path.Combine(projectRoot, BuildRoot, folderName + ".zip");
        if (Directory.Exists(buildFolder)) {
            Directory.Delete(buildFolder, true);
        }
        Directory.CreateDirectory(buildFolder);

        BuildPlayerOptions options = new() {
            scenes = scenes,
            locationPathName = Path.Combine(buildFolder, exeName),
            target = target,
            targetGroup = BuildTargetGroup.Standalone,
            options = BuildOptions.None,
        };

        BuildReport report = BuildPipeline.BuildPlayer(options);
        if (report.summary.result != BuildResult.Succeeded) {
            Debug.LogError($"[BuildLinux] Build failed: {report.summary.result} ({report.summary.totalErrors} errors). See the console.");
            return;
        }

        try {
            if (File.Exists(zipPath)) {
                File.Delete(zipPath);
            }
            // The zip contains the folder itself, so it extracts into NSMB-MarioVsLuigi-Linux/.
            ZipFile.CreateFromDirectory(buildFolder, zipPath, System.IO.Compression.CompressionLevel.Optimal, true);
        } catch (Exception e) {
            Debug.LogError($"[BuildLinux] Build OK but zipping failed: {e.Message}\nThe build is in {buildFolder}");
            return;
        }

        long sizeMb = new FileInfo(zipPath).Length / (1024 * 1024);
        Debug.Log($"[BuildLinux] Done: {zipPath} ({sizeMb} MB, {scenes.Length} scenes).");
        EditorUtility.RevealInFinder(zipPath);
    }
}
