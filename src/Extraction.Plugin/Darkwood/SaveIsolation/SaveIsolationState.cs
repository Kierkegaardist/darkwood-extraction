using System;
using System.IO;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Darkwood.SaveIsolation
{
    /// <summary>
    /// Owns the redirected save root. Vanilla data in persistentDataPath/1_4Save must never be touched,
    /// so every failure here disables extraction instead of falling back to native paths.
    /// </summary>
    public static class SaveIsolationState
    {
        public const string ExtractionFolderName = "1_4Save_Extraction";

        public static string ExtractionRoot { get; private set; } = string.Empty;
        public static string NativeRoot { get; private set; } = string.Empty;
        public static string CampaignRoot { get; private set; } = string.Empty;

        /// <summary>The redirect patches are in place. Says nothing about what a live SaveManager resolved.</summary>
        public static bool PatchesInstalled { get; private set; }

        /// <summary>A SaveManager has started, so its real paths have to be validated.</summary>
        public static bool SaveManagerObserved { get; private set; }

        /// <summary>The game has asked for a save directory at least once.</summary>
        public static bool AnySavePathRead { get; private set; }

        /// <summary>
        /// Before any SaveManager exists the installed redirects are enough; afterwards the paths of the newest
        /// SaveManager must have been checked too.
        /// </summary>
        public static bool RuntimeIsolationVerified
        {
            get { return PatchesInstalled && !KillSwitchTripped && (!SaveManagerObserved || _livePathsValidated); }
        }

        /// <summary>Current state, not a startup flag: turns false as soon as anything leaks.</summary>
        public static bool IsHealthy
        {
            get { return RuntimeIsolationVerified; }
        }

        public static bool Verified
        {
            get { return IsHealthy; }
        }

        /// <summary>True when no native save write may reach the disk, whatever path it would use.</summary>
        public static bool WritesBlocked
        {
            get { return KillSwitchTripped || !string.IsNullOrEmpty(PluginServices.StartupFailure); }
        }

        public static bool KillSwitchTripped { get; private set; }
        public static string FailureReason { get; private set; } = string.Empty;

        /// <summary>When false, native Save() during extraction runs its onSaved callbacks without writing.</summary>
        public static bool AllowNativeDiskWrite { get; set; }

        private static bool _livePathsValidated;

        /// <summary>Computes the roots and creates directories. Verified stays false until MarkPatchesInstalled.</summary>
        public static bool InitializeEarly()
        {
            if (KillSwitchTripped)
                return false;

            try
            {
                ComputeRoots();
                EnsureDirectories();
                return !KillSwitchTripped;
            }
            catch (Exception ex)
            {
                TripKillSwitch("Could not initialize the isolated save root: " + ex.Message);
                return false;
            }
        }

        public static void EnsureDirectories()
        {
            if (string.IsNullOrEmpty(ExtractionRoot))
                ComputeRoots();
            if (!IsPathInsideExtractionRoot(NativeRoot) || !IsPathInsideExtractionRoot(CampaignRoot))
                throw new InvalidOperationException("Redirected roots are not inside " + ExtractionRoot);

            Directory.CreateDirectory(NativeRoot);
            Directory.CreateDirectory(CampaignRoot);
        }

        internal static void MarkPatchesInstalled()
        {
            PatchesInstalled = true;
            PublishHealth();
        }

        /// <summary>A new SaveManager is starting; the previous one's validation does not count for it.</summary>
        internal static void MarkSaveManagerObserved()
        {
            SaveManagerObserved = true;
            _livePathsValidated = false;
            PublishHealth();
        }

        internal static void MarkSavePathRead()
        {
            AnySavePathRead = true;
        }

        internal static void MarkLivePathsValidated()
        {
            SaveManagerObserved = true;
            _livePathsValidated = true;
            PublishHealth();
        }

        private static void PublishHealth()
        {
            PluginServices.SaveIsolationVerified = IsHealthy;
        }

        /// <summary>
        /// Canonical containment test. The trailing separator stops sibling folders that merely share
        /// the prefix from passing, and GetFullPath collapses any ".." segments first.
        /// </summary>
        public static bool IsPathInsideExtractionRoot(string path)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(ExtractionRoot))
                return false;

            try
            {
                var root = WithTrailingSeparator(Path.GetFullPath(ExtractionRoot));
                var candidate = WithTrailingSeparator(Path.GetFullPath(path));
                return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void TripKillSwitch(string reason)
        {
            var first = !KillSwitchTripped;
            KillSwitchTripped = true;
            PublishHealth();
            if (first)
                FailureReason = reason ?? "Unknown save isolation failure";

            try
            {
                var live = Singleton<SaveManager>.Instance;
                if (live != null)
                    live.dontSave = true;
            }
            catch (Exception)
            {
                // The write guard patches still block disk access when SaveManager is unavailable.
            }

            PluginServices.Diagnostics?.LogError("[SaveIsolation] KILL SWITCH: " + reason);
            PluginServices.Diagnostics?.RecordCheck("save-isolation", "kill-switch", false, reason);
        }

        /// <summary>Applies the no-disk-write policy to a SaveManager instance.</summary>
        public static void ApplyWritePolicy(SaveManager manager)
        {
            if (manager == null)
                return;
            if (WritesBlocked || (PluginServices.IsInExtractionMode && !AllowNativeDiskWrite))
                manager.dontSave = true;
        }

        private static void ComputeRoots()
        {
            var basePath = Application.persistentDataPath;
            if (string.IsNullOrEmpty(basePath))
                throw new InvalidOperationException("Application.persistentDataPath is empty.");

            ExtractionRoot = Path.Combine(basePath, ExtractionFolderName);
            // Darkwood appends "/prof1" and similar itself, so these have no trailing separator.
            NativeRoot = Path.Combine(ExtractionRoot, "Native").Replace('\\', '/');
            CampaignRoot = Path.Combine(ExtractionRoot, "Campaign");

            PluginServices.SaveIsolationRoot = ExtractionRoot;
            PluginServices.NativeSaveRoot = NativeRoot;
            PluginServices.CampaignSaveRoot = CampaignRoot;
        }

        private static string WithTrailingSeparator(string path)
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                   + Path.DirectorySeparatorChar;
        }
    }
}
