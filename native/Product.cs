namespace PhraseNow
{
    internal static class Product
    {
        internal const string Name = "PhraseNow";
        internal const string Publisher = "PhraseNow contributors";
        internal const string Executable = "PhraseNow.exe";
        internal const string Maintenance = "PhraseNowMaintenance.exe";
        internal const string Setup = "PhraseNowSetup.exe";
        internal const string OfflineSetup = "PhraseNowSetup-Offline.exe";

        // The original installation and data identity also identifies the
        // older desktop process, preserving an in-place update and history.
        internal const string InstallationId = "WhisperDictation";
        internal const string DesktopMutex = @"Local\" + InstallationId + ".Desktop";
        internal const string SetupMutex = @"Local\" + InstallationId + ".Setup";
    }
}
