using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RiderLauncher
{
    internal static class ToolboxRiderFinder
    {
        private static readonly Version MaxVersion = new Version(32767, 32767, 32767);
        private static readonly Regex VersionNumberExtractor = new Regex(@"[0-9]+\.[0-9]+\.[0-9]+");

        public static bool TryGetLatestActiveExecutable(out string path)
        {
            path = GetActiveExecutables()
                .OrderByDescending(f => Version.TryParse(VersionNumberExtractor.Match(f.Build).Value, out var version) ? version : MaxVersion)
                .Select(f => f.Path).FirstOrDefault();
            return path != null;
        }

        // Changed to a tuple of the build and the system installation path for Rider on Windows as the path may not be
        // installed into the toolbox apps folder, especially if the toolbox app was installed after Rider was installed.
        //
        // Also, the directory name of the Rider installation may not contain a full 3 set version number, and may only have a
        // single number such as `242`.
        private static IEnumerable<(string Path, string Build)> GetActiveExecutables()
        {
            var pathsFromState = GetRiderPathsFromState(jsonData =>
            {
                return jsonData
                    .Where(x => (string) x["toolId"] == "Rider")
                    // Unknown if we should use "buildNumber" (e.g. "253.29346.144") or "displayVersion" (e.g. "2025.3.1").
                    // Set to use buildNumber as that is what is seemingly used in the other methods.
                    .Select(x => ((string) x["launchCommand"], (string) x["buildNumber"]));
            });

            var appLocation = GetAppLocation();

            // Create empty enumerable just incase pathsFromState actually returns something and to continue anyway...
            var pathsFromChannelSettingsJson = Enumerable.Empty<(string path, string build)>();
            var pathsFromHistoryJson = Enumerable.Empty<(string path, string build)>();

            if (!string.IsNullOrWhiteSpace(appLocation))
            {
                pathsFromChannelSettingsJson = GetRiderPaths(appLocation, ".channel.settings.json", jsonData =>
                {
                    if (jsonData["active-application"] is JObject activeApp && activeApp["builds"] is JArray buildArray)
                    {
                        return buildArray.Values<string>();
                    }

                    return Enumerable.Empty<string>();
                });

                pathsFromHistoryJson = GetRiderPaths(appLocation, ".history.json", jsonData =>
                {
                    if (jsonData.ContainsKey("history"))
                    {
                        return jsonData["history"]
                            .Where(x => ((string) x["action"] == "install" || (string) x["action"] == "update") &&
                                        (string) x["item"]?["id"] == "Rider")
                            .Select(x => (string) x["item"]?["build"]);
                    }

                    return Enumerable.Empty<string>();
                });
            }

            foreach (var riderPath in pathsFromChannelSettingsJson.Concat(pathsFromHistoryJson).Concat(pathsFromState))
            {
                yield return riderPath;
            }
        }

        private static IEnumerable<(string path, string build)> GetRiderPaths(string basePath, string jsonFileName, Func<JObject, IEnumerable<string>> getRiderBuilds)
        {
            foreach (var jsonFile in Directory.EnumerateFiles(basePath, jsonFileName, SearchOption.AllDirectories))
            {
                var jsonData = ReadJson(jsonFile);
                var jsonFileDirectory = Path.GetDirectoryName(jsonFile);
                
                foreach (var build in getRiderBuilds(jsonData).Where(x => string.IsNullOrEmpty(x) == false))
                {
                    var riderPath = Path.Combine(jsonFileDirectory, build, "bin", "rider64.exe");
                    if (File.Exists(riderPath))
                    {
                        yield return (riderPath, build);
                    }
                }
            }
        }

        // We do not use the "GetAppLocation" and preserve the entirety of the original (before pr #13) "GetActiveExecutables"
        // method because the path could potentially not contain a valid version scheme. As well, more than likely the
        // executable may not be located in the return value of "GetToolboxPath" as that could also be null.
        private static IEnumerable<(string path, string build)> GetRiderPathsFromState(Func<IEnumerable<JObject>, IEnumerable<(string path, string build)>> getRiderBuilds)
        {
            var toolboxPath = GetToolboxPath();
            var statePath = Path.Combine(toolboxPath, "state.json");

            if (File.Exists(statePath))
            {
                JObject state = ReadJson(statePath);

                if (state.ContainsKey("tools") && state["tools"] != null)
                {
                    var toolboxInstallLocation = state["tools"].Values<JObject>();

                    foreach (var tuple in getRiderBuilds(toolboxInstallLocation).Where(x => string.IsNullOrEmpty(x.build) == false && string.IsNullOrEmpty(x.path) == false))
                    {
                        if (File.Exists(tuple.path))
                        {
                            yield return tuple;
                        }
                    }
                }
            }
        }

        private static string GetAppLocation()
        {
            var toolboxPath = GetToolboxPath();

            var settingsPath = Path.Combine(toolboxPath, ".settings.json");

            if (File.Exists(settingsPath))
            {
                JObject settings = ReadJson(settingsPath);
                    
                if (settings.ContainsKey("install_location"))
                {
                    var toolboxInstallLocation = settings["install_location"].Value<string>();
                    if (!string.IsNullOrWhiteSpace(toolboxInstallLocation))
                    {
                        return NullIfNotExists(Path.Combine(toolboxInstallLocation, "apps", "Rider"));
                    }
                }
            }

            return NullIfNotExists(Path.Combine(toolboxPath, "apps", "Rider"));
        }

        private static JObject ReadJson(string file)
        {
            using (var reader = File.OpenText(file))
            {
                using (var jsonReader = new JsonTextReader(reader))
                {
                    return JObject.Load(jsonReader);
                }
            }
        }

        private static string NullIfNotExists(string path) => (!string.IsNullOrWhiteSpace(path)) && Directory.Exists(path) ? path : null;

        private static string GetToolboxPath()
        {
            if (OperatingSystem.IsWindows())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"JetBrains\Toolbox");
            if (OperatingSystem.IsLinux())
                return Path.Combine(Environment.GetEnvironmentVariable("HOME"), ".local/share/JetBrains/Toolbox");
            if (OperatingSystem.IsMacOS())
                return Path.Combine(Environment.GetEnvironmentVariable("HOME"), "Library/Application Support/JetBrains/Toolbox");
            return null;
        }
    }

    public static class OperatingSystem
    {
        public static bool IsWindows() =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        public static bool IsMacOS() =>
            RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

        public static bool IsLinux() =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
    }
}