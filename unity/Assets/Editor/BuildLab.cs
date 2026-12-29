using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;

/// <summary>Packs every shader of the project into the bundle the mod embeds.</summary>
public static class BuildLab
{
    public static void Build()
    {
        Directory.CreateDirectory("Output");
        var report = new List<string>();
        try
        {
            var files = Directory.GetFiles("Assets").Select(f => f.Replace('\\', '/')).Where(f => f.EndsWith(".shader") || f.EndsWith(".compute")).ToArray();
            foreach (var file in files)
            {
                var messages = file.EndsWith(".compute")
                    ? ShaderUtil.GetComputeShaderMessages(AssetDatabase.LoadAssetAtPath<ComputeShader>(file))
                    : ShaderUtil.GetShaderMessages(AssetDatabase.LoadAssetAtPath<Shader>(file));
                foreach (var m in messages) report.Add($"{file} {m.severity} {m.line}: {m.message}");
                if (messages.Any(m => m.severity == ShaderCompilerMessageSeverity.Error)) throw new Exception(file + " does not compile");
            }
            var build = new AssetBundleBuild { assetBundleName = "radiance", assetNames = files };
            if (!BuildPipeline.BuildAssetBundles("Output", new[] { build }, BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, BuildTarget.StandaloneWindows64))
                throw new Exception("bundle build failed");
            foreach (var file in files.Where(f => f.EndsWith(".shader")))
                foreach (var m in ShaderUtil.GetShaderMessages(AssetDatabase.LoadAssetAtPath<Shader>(file)).Where(m => m.severity == ShaderCompilerMessageSeverity.Error)) throw new Exception($"{file} {m.line}: {m.message}");
            File.Copy("Output/radiance", "../Assets/radiance", true);
            report.Add($"OK {files.Length} files, {new FileInfo("Output/radiance").Length / 1024} KB");
        }
        catch (Exception e)
        {
            report.Add("FAIL " + e.Message);
            EditorApplication.Exit(1);
        }
        finally { File.WriteAllLines("Output/bundle.txt", report); }
    }
}
