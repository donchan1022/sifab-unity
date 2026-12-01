using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEditor;
using UnityEditor.Build.Reporting;

namespace OHTFab
{
    public static class FabWebBuild
    {
        // Unity CLI: -buildTarget WebGL -executeMethod OHTFab.FabWebBuild.Build -fabWebOutput <folder>
        public static void Build()
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.WebGL, BuildTarget.WebGL))
                throw new InvalidOperationException("Install Web Build Support for this Unity Editor.");

            string[] args = Environment.GetCommandLineArgs();
            int outputArg = Array.IndexOf(args, "-fabWebOutput");
            if (outputArg < 0 || outputArg + 1 >= args.Length)
                throw new ArgumentException("Pass -fabWebOutput with the Web build folder.");

            string output = Path.GetFullPath(args[outputArg + 1]);
            string project = Path.GetDirectoryName(Application.dataPath);
            string template = File.ReadAllText(Path.Combine(project, "Tools", "Web", "index.html"));
            var compression = PlayerSettings.WebGL.compressionFormat;
            try
            {
                // Both the standalone preview and the team server serve ordinary WebGL assets.
                PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Disabled;
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { "Assets/Scenes/SampleScene.unity" },
                    locationPathName = output,
                    target = BuildTarget.WebGL,
                    options = args.Contains("-fabDevelopment") ? BuildOptions.Development : BuildOptions.None
                });
                if (report.summary.result != BuildResult.Succeeded)
                    throw new InvalidOperationException("FAB Web build failed: " + report.summary.result);
            }
            finally
            {
                PlayerSettings.WebGL.compressionFormat = compression;
            }

            var generated = File.ReadAllText(Path.Combine(output, "index.html"));
            var match = Regex.Match(generated, @"[\w.-]+(?=\.loader\.js)");
            if (!match.Success) throw new InvalidOperationException("The generated Unity loader name is missing.");
            string name = match.Value;
            foreach (string suffix in new[] { ".loader.js", ".framework.js", ".wasm", ".data" })
                if (!File.Exists(Path.Combine(output, "Build", name + suffix)))
                    throw new InvalidOperationException("Missing WebGL file " + name + suffix);
            File.WriteAllText(Path.Combine(output, "index.html"), template.Replace("__BUILD_NAME__", name));
        }
    }
}
