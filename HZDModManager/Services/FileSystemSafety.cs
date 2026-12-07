using System.IO;

namespace HZDModManager.Services
{
    internal static class FileSystemSafety
    {
        public static void ClearReadOnlyAttribute(string path)
        {
            if (!File.Exists(path))
                return;

            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, FileAttributes.Normal);
        }

        public static void DeleteFile(string path)
        {
            if (!File.Exists(path))
                return;

            ClearReadOnlyAttribute(path);
            File.Delete(path);
        }

        public static void DeleteDirectory(string path)
        {
            if (!Directory.Exists(path))
                return;

            foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                ClearReadOnlyAttribute(file);

            Directory.Delete(path, recursive: true);
        }
    }
}
