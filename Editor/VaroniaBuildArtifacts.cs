using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace VaroniaBackOffice
{
    internal static class VaroniaBuildArtifacts
    {
        internal const string GameArchive = "Game.zip";
        internal const string ContentArchive = "Content.zip";
        internal const string PackagingFolder = ".varonia-packaging";
        private const string PublishingFolder = ".varonia-staging";

        internal static string ResolveSevenZip(string configuredPath)
        {
            if (string.IsNullOrWhiteSpace(configuredPath))
                throw new FileNotFoundException("Set the 7-Zip path before creating an archive.");

            string path = Path.GetFullPath(configuredPath.Trim().Trim('"'));
            if (Directory.Exists(path)) path = Path.Combine(path, "7z.exe");
            if (!File.Exists(path)) throw new FileNotFoundException("7-Zip not found: " + path, path);
            return path;
        }

        internal static void ReplaceFile(string source, string destination)
        {
            if (File.Exists(destination))
                File.Replace(source, destination, null);
            else
                File.Move(source, destination);
        }

        internal static void InstallArchives(string staging, string buildDirectory, bool hasContent)
        {
            string content = Path.Combine(buildDirectory, ContentArchive);
            string backup = Path.Combine(staging, "previous-content.zip");
            bool previousContent = File.Exists(content);

            if (hasContent && previousContent)
                File.Replace(Path.Combine(staging, ContentArchive), content, backup);
            else if (hasContent)
                File.Move(Path.Combine(staging, ContentArchive), content);
            else if (previousContent)
                File.Move(content, backup);

            try
            {
                ReplaceFile(Path.Combine(staging, GameArchive), Path.Combine(buildDirectory, GameArchive));
            }
            catch (Exception failure)
            {
                try
                {
                    if (previousContent)
                        ReplaceFile(backup, content);
                    else if (hasContent)
                        File.Delete(content);
                }
                catch (Exception recoveryFailure)
                {
                    throw new IOException("Could not restore the archives. Backup files: " + staging,
                        new AggregateException(failure, recoveryFailure));
                }

                throw;
            }
        }

        internal static void ValidateGameArchive(string archivePath, string gameId)
        {
            using (var file = File.OpenRead(archivePath))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Read))
            {
                var version = archive.GetEntry("version.json");
                if (version == null)
                    throw new InvalidDataException("Game.zip does not contain version.json.");

                using (var reader = new StreamReader(version.Open()))
                {
                    var metadata = JObject.Parse(reader.ReadToEnd());
                    var appValue = metadata["AppValue"];
                    var rendition = metadata["Version"];
                    if (appValue?.Type != JTokenType.Integer ||
                        (int)appValue != int.Parse(gameId, CultureInfo.InvariantCulture) ||
                        rendition?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)rendition))
                    {
                        throw new InvalidDataException("The Game.zip metadata does not match this game.");
                    }
                }
            }
        }

        internal static string Publish(string serverRoot, string gameId, string versionName, bool keepSameDayBuilds,
            string gameArchive, string contentArchive)
        {
            // The holding area and destination are on the same share, so a directory rename
            // publishes a complete version without streaming files into the final directory.
            string gameDirectory = Path.Combine(serverRoot, gameId);
            string holdingArea = Path.Combine(gameDirectory, PublishingFolder);
            Directory.CreateDirectory(holdingArea);
            using (var publishLock = new FileStream(Path.Combine(holdingArea, "publish.lock"),
                       FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                string work = Path.Combine(holdingArea, Guid.NewGuid().ToString("N"));
                string staging = Path.Combine(work, "ready");
                string previous = Path.Combine(work, "previous");
                Directory.CreateDirectory(staging);
                bool keepRecoveryFiles = false;
                try
                {
                    string stagedGame = Path.Combine(staging, GameArchive);
                    File.Copy(gameArchive, stagedGame);
                    ValidateGameArchive(stagedGame, gameId);
                    if (contentArchive != null)
                        File.Copy(contentArchive, Path.Combine(staging, ContentArchive));

                    string destination = GetDestination(gameDirectory, versionName, keepSameDayBuilds);
                    if (!Directory.Exists(destination))
                    {
                        Directory.Move(staging, destination);
                        return destination;
                    }

                    // Replacement is only for a directory managed by the builder.
                    if (Directory.EnumerateFileSystemEntries(destination).Any(path =>
                        Directory.Exists(path) ||
                        !(Path.GetFileName(path).Equals(GameArchive, StringComparison.OrdinalIgnoreCase) ||
                          Path.GetFileName(path).Equals(ContentArchive, StringComparison.OrdinalIgnoreCase))))
                    {
                        throw new IOException("The server folder contains other files: " + destination);
                    }

                    // If a remote rename has an uncertain result, leave any backup available.
                    keepRecoveryFiles = true;
                    Directory.Move(destination, previous);
                    try
                    {
                        Directory.Move(staging, destination);
                    }
                    catch (Exception publishFailure)
                    {
                        try
                        {
                            Directory.Move(previous, destination);
                        }
                        catch (Exception restoreFailure)
                        {
                            throw new IOException("Publishing and recovery failed. Backup: " + previous,
                                new AggregateException(publishFailure, restoreFailure));
                        }
                        keepRecoveryFiles = false;
                        throw;
                    }

                    keepRecoveryFiles = false;
                    return destination;
                }
                finally
                {
                    if (!keepRecoveryFiles) CleanStaging(work);
                }
            }
        }

        private static string GetDestination(string gameDirectory, string versionName, bool keepSameDayBuilds)
        {
            string destination = Path.Combine(gameDirectory, versionName);
            if (!keepSameDayBuilds) return destination;

            int suffixIndex = versionName.IndexOf('_');
            string date = suffixIndex < 0 ? versionName : versionName.Substring(0, suffixIndex);
            string suffix = suffixIndex < 0 ? "" : versionName.Substring(suffixIndex);
            for (int sequence = 1; Directory.Exists(destination); sequence++)
                destination = Path.Combine(gameDirectory, date + "." + sequence + suffix);

            return destination;
        }

        internal static void CleanStaging(string directory)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            catch (IOException e)
            {
                Debug.LogWarning("[VaroniaBuild] Could not fully clean up temporary files: " + e.Message);
            }
            catch (UnauthorizedAccessException e)
            {
                Debug.LogWarning("[VaroniaBuild] Could not fully clean up temporary files: " + e.Message);
            }
        }
    }
}
