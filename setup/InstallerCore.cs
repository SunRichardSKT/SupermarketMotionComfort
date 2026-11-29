using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace SupermarketMotionComfort
{
    internal sealed class UpdateManifest
    {
        public string version { get; set; }
        public string url { get; set; }
        public string sha256 { get; set; }
    }

    internal static class InstallerCore
    {
        private const string Game = "Supermarket Together";
        private const string Plugin = "BepInEx/plugins/SupermarketMotionComfort.dll";
        private const string Core = "BepInEx/core/BepInEx.dll";
        private const string Proxy = "winhttp.dll";
        private const string DoorstopConfig = "doorstop_config.ini";
        private const string Latest = Product.Releases + "latest/download/update.json";
        private const int MaxPackageBytes = 8 * 1024 * 1024;

        public static UpdateManifest FetchLatest(CancellationToken token)
        {
            string json = Encoding.UTF8.GetString(Download(Latest, 65536, token));
            var manifest = new JavaScriptSerializer().Deserialize<UpdateManifest>(json);
            if (manifest == null || !IsReleaseVersion(manifest.version) ||
                manifest.url != PackageUrl(manifest.version) ||
                !Regex.IsMatch(manifest.sha256 ?? "", @"\A[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("GitHub 上的更新清单格式有误。");
            return manifest;
        }

        public static byte[] FetchPackage(UpdateManifest manifest, CancellationToken token)
        {
            byte[] package = Download(PackageUrl(manifest.version), MaxPackageBytes, token);
            using (var sha = SHA256.Create())
            {
                string hash = BitConverter.ToString(sha.ComputeHash(package)).Replace("-", "");
                if (!string.Equals(hash, manifest.sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("下载校验失败，请重试。");
            }
            return package;
        }

        private static bool IsReleaseVersion(string version)
        {
            return version != null && Regex.IsMatch(version, @"\A[0-9]+\.[0-9]+\.[0-9]+\z") &&
                Version.TryParse(version, out _);
        }

        private static string PackageUrl(string version)
        {
            return Product.Releases + "download/v" + version + "/SupermarketMotionComfort-" + version + ".zip";
        }

        private static byte[] Download(string url, int limit, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "SupermarketMotionComfort-Setup/" + Product.Version;
            request.Timeout = request.ReadWriteTimeout = 20000;
            using (token.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (response.ResponseUri.Scheme != Uri.UriSchemeHttps || response.ContentLength > limit)
                    throw new InvalidDataException("更新文件的地址或大小不符合预期。");
                using (var stream = response.GetResponseStream())
                    return ReadBytes(stream, limit, token);
            }
        }

        private static byte[] ReadBytes(Stream input, int limit, CancellationToken token)
        {
            using (var output = new MemoryStream())
            {
                var buffer = new byte[32768];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (output.Length + read > limit)
                        throw new InvalidDataException("安装文件超过大小上限。");
                    output.Write(buffer, 0, read);
                }
                return output.ToArray();
            }
        }

        public static byte[] EmbeddedPackage()
        {
            return Embedded("comfort.zip");
        }

        private static byte[] Embedded(string name)
        {
            using (var stream = typeof(InstallerCore).Assembly.GetManifestResourceStream(name))
            {
                if (stream == null)
                    throw new InvalidDataException("EXE 缺少内置安装文件。");
                return ReadBytes(stream, MaxPackageBytes, CancellationToken.None);
            }
        }

        public static string[] FindGames()
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
            {
                if (key?.GetValue("SteamPath") is string steam)
                    roots.Add(steam);
            }
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
            var libraries = new HashSet<string>(roots, StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
            {
                string file = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(file))
                    continue;
                foreach (Match match in Regex.Matches(File.ReadAllText(file), "\"path\"\\s*\"([^\"]+)\""))
                    libraries.Add(match.Groups[1].Value.Replace(@"\\", @"\"));
            }

            return libraries.SelectMany(library =>
            {
                string apps = Path.Combine(library, "steamapps");
                string manifest = Path.Combine(apps, "appmanifest_2709570.acf");
                string folder = File.Exists(manifest)
                    ? Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s*\"([^\"]+)\"").Groups[1].Value
                    : "";
                return new[] { Path.Combine(apps, "common", folder), Path.Combine(apps, "common", Game) };
            }).Where(IsGameDirectory).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static bool IsGameDirectory(string path)
        {
            return !string.IsNullOrWhiteSpace(path) && File.Exists(Path.Combine(path, Game + ".exe")) &&
                File.Exists(Path.Combine(path, Game + "_Data", "Managed", "Assembly-CSharp.dll"));
        }

        public static Version InstalledVersion(string directory)
        {
            string dll = SafeTarget(directory, Plugin);
            return File.Exists(dll) ? AssemblyName.GetAssemblyName(dll).Version : null;
        }

        public static bool HasLoader(string directory)
        {
            return File.Exists(SafeTarget(directory, Core)) && File.Exists(SafeTarget(directory, Proxy)) &&
                File.Exists(SafeTarget(directory, DoorstopConfig));
        }

        private static string SafeTarget(string directory, string relative)
        {
            string path = Path.GetFullPath(directory);
            foreach (string part in relative.Split('/'))
            {
                if (part.Length == 0 || part.EndsWith(".") || part.EndsWith(" ") ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("安装包包含无效路径。");
                path = Path.Combine(path, part);
                if ((File.Exists(path) || Directory.Exists(path)) &&
                    (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("目标包含链接，请使用实际的 Steam 游戏目录。");
            }
            return path;
        }

        private static bool GameRunning()
        {
            var processes = Process.GetProcessesByName(Game);
            foreach (var process in processes)
                process.Dispose();
            return processes.Length > 0;
        }

        public static bool Install(string directory, byte[] package, string version, CancellationToken token)
        {
            if (!IsGameDirectory(directory))
                throw new DirectoryNotFoundException("请选择包含 Supermarket Together.exe 的游戏目录。");
            if (!IsReleaseVersion(version))
                throw new InvalidDataException("安装版本格式有误。");
            var expected = new Version(version + ".0");
            if (InstalledVersion(directory) > expected)
                return false;

            byte[] plugin;
            using (var archive = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read))
            {
                var matches = archive.Entries.Where(entry => entry.FullName == Plugin).ToArray();
                if (matches.Length != 1)
                    throw new InvalidDataException("安装包应包含一个 Mod 文件。");
                using (var stream = matches[0].Open())
                    plugin = ReadBytes(stream, MaxPackageBytes, token);
            }

            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { { Plugin, plugin } };
            string core = SafeTarget(directory, Core);
            bool hasLoader = HasLoader(directory);
            if (hasLoader && AssemblyName.GetAssemblyName(core).Version.Major != 5)
                throw new IOException("当前 BepInEx 版本不兼容，需要 BepInEx 5。");

            if (!hasLoader)
            {
                using (var archive = new ZipArchive(new MemoryStream(Embedded("bepinex.zip")), ZipArchiveMode.Read))
                {
                    foreach (var entry in archive.Entries)
                    {
                        string target = SafeTarget(directory, entry.FullName);
                        using (var stream = entry.Open())
                        {
                            byte[] data = ReadBytes(stream, MaxPackageBytes, token);
                            if (File.Exists(target))
                            {
                                if (!File.ReadAllBytes(target).SequenceEqual(data))
                                    throw new IOException("现有加载器文件冲突：" + entry.FullName);
                            }
                            else
                                files.Add(entry.FullName, data);
                        }
                    }
                }
            }

            // Keep the old plugin intact until the new file's identity and version are verified.
            var staged = new List<(string target, string temporary, string backup)>();
            var applied = new Stack<(string target, string backup)>();
            string suffix = ".comfort-" + Guid.NewGuid().ToString("N");
            try
            {
                foreach (var pair in files.OrderBy(item => item.Key == Proxy ? 1 : 0))
                {
                    token.ThrowIfCancellationRequested();
                    string target = SafeTarget(directory, pair.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    string temporary = target + suffix + ".tmp";
                    string backup = File.Exists(target) ? target + suffix + ".bak" : null;
                    staged.Add((target, temporary, backup));
                    File.WriteAllBytes(temporary, pair.Value);
                    if (pair.Key == Plugin)
                    {
                        var assembly = AssemblyName.GetAssemblyName(temporary);
                        if (assembly.Name != "SupermarketMotionComfort" || assembly.Version != expected)
                            throw new InvalidDataException("Mod 文件身份或版本与清单不符。");
                    }
                }

                foreach (var item in staged)
                {
                    token.ThrowIfCancellationRequested();
                    if (GameRunning())
                        throw new IOException("请退出《Supermarket Together》后再安装。");
                    if (item.backup == null)
                        File.Move(item.temporary, item.target);
                    else
                        File.Replace(item.temporary, item.target, item.backup);
                    applied.Push((item.target, item.backup));
                }
            }
            catch (Exception error)
            {
                var recoveryErrors = new List<string>();
                while (applied.Count > 0)
                {
                    var item = applied.Pop();
                    try
                    {
                        if (item.backup == null)
                            File.Delete(item.target);
                        else
                            File.Replace(item.backup, item.target, null);
                    }
                    catch (IOException) { recoveryErrors.Add(item.backup ?? item.target); }
                    catch (UnauthorizedAccessException) { recoveryErrors.Add(item.backup ?? item.target); }
                }
                if (recoveryErrors.Count != 0)
                    throw new IOException("安装失败，以下文件需要手动恢复：" +
                        Environment.NewLine + string.Join(Environment.NewLine, recoveryErrors), error);
                throw;
            }
            finally
            {
                foreach (var item in staged)
                    File.Delete(item.temporary);
            }
            foreach (var item in applied)
                if (item.backup != null)
                    File.Delete(item.backup);
            return true;
        }
    }
}
