using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;

namespace HZDTools.Core
{
    public class SoundManager
    {
        private readonly MediaPlayer _bgmPlayer = new();
        private readonly List<MediaPlayer> _activeSfxPlayers = new();
        private readonly string? _audioFolder;
        private bool _hasBgmFile;

        public bool IsMusicMuted { get; private set; }
        public bool IsSfxMuted { get; private set; }

        public SoundManager()
        {
            _audioFolder = ResolveAudioFolder();
            InitializeBgm();
        }

        private static string? ResolveAudioFolder()
        {
            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "Assets", "Audio"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "Assets", "Audio"))
            };

            foreach (string dir in candidates)
            {
                if (Directory.Exists(dir) && Directory.GetFiles(dir).Length > 0)
                    return dir;
            }

            string defaultDir = candidates[0];
            Directory.CreateDirectory(defaultDir);
            return defaultDir;
        }

        private void InitializeBgm()
        {
            if (string.IsNullOrEmpty(_audioFolder) || !Directory.Exists(_audioFolder))
                return;

            try
            {
                string[] sfxPrefixes = { "click", "tab", "deploy", "success", "toggle", "hover", "error", "sfx" };
                var audioFiles = Directory.GetFiles(_audioFolder)
                    .Where(f =>
                        f.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".wma", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                // Priorizar archivos llamados menu/theme/bgm/music; si no, tomar el primero que no sea SFX
                string? musicFile = audioFiles.FirstOrDefault(f =>
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    return name.Contains("menu", StringComparison.OrdinalIgnoreCase) ||
                           name.Contains("theme", StringComparison.OrdinalIgnoreCase) ||
                           name.Contains("music", StringComparison.OrdinalIgnoreCase) ||
                           name.Contains("bgm", StringComparison.OrdinalIgnoreCase);
                })
                    ?? audioFiles.FirstOrDefault(f =>
                    {
                        string name = Path.GetFileNameWithoutExtension(f);
                        return !sfxPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                    });

                if (!string.IsNullOrEmpty(musicFile))
                {
                    _bgmPlayer.Open(new Uri(musicFile, UriKind.Absolute));
                    _bgmPlayer.Volume = 0.30;
                    _bgmPlayer.MediaEnded += (s, e) =>
                    {
                        _bgmPlayer.Position = TimeSpan.Zero;
                        if (!IsMusicMuted) _bgmPlayer.Play();
                    };
                    _hasBgmFile = true;
                }
            }
            catch
            {
                _hasBgmFile = false;
            }
        }

        public void StartMusic()
        {
            if (IsMusicMuted || !_hasBgmFile) return;
            try
            {
                _bgmPlayer.Play();
            }
            catch { }
        }

        public bool ToggleMusic()
        {
            IsMusicMuted = !IsMusicMuted;
            try
            {
                if (IsMusicMuted)
                    _bgmPlayer.Pause();
                else if (_hasBgmFile)
                    _bgmPlayer.Play();
            }
            catch { }

            return IsMusicMuted;
        }

        public bool ToggleSfx()
        {
            IsSfxMuted = !IsSfxMuted;
            if (!IsSfxMuted)
                PlayClick();

            return IsSfxMuted;
        }

        public void PlayClick() => PlaySfx("click", 880, 42);
        public void PlayToggle() => PlaySfx("toggle", 1120, 48);
        public void PlayTabSwitch() => PlaySfx("tab", 640, 55);
        public void PlaySuccess() => PlaySfx("deploy", 1046, 95);
        public void PlayRemove() => PlaySfx("error", 420, 75);

        private void PlaySfx(string baseName, double fallbackFreqHz, int fallbackDurationMs)
        {
            if (IsSfxMuted) return;

            try
            {
                string? fileToPlay = FindSfxFile(baseName);
                if (string.IsNullOrEmpty(fileToPlay))
                    fileToPlay = EnsureGeneratedToneFile(baseName, fallbackFreqHz, fallbackDurationMs);

                if (string.IsNullOrEmpty(fileToPlay) || !File.Exists(fileToPlay))
                    return;

                var player = new MediaPlayer();
                player.Volume = 0.55;
                player.MediaEnded += (s, e) =>
                {
                    player.Close();
                    _activeSfxPlayers.Remove(player);
                };
                player.MediaFailed += (s, e) =>
                {
                    player.Close();
                    _activeSfxPlayers.Remove(player);
                };

                _activeSfxPlayers.Add(player);
                player.Open(new Uri(fileToPlay, UriKind.Absolute));
                player.Play();
            }
            catch { }
        }

        private string? FindSfxFile(string baseName)
        {
            if (string.IsNullOrEmpty(_audioFolder) || !Directory.Exists(_audioFolder))
                return null;

            foreach (string ext in new[] { ".wav", ".mp3", ".wma" })
            {
                string candidate = Path.Combine(_audioFolder, baseName + ext);
                if (File.Exists(candidate))
                    return candidate;
            }

            return null;
        }

        private static string EnsureGeneratedToneFile(string key, double frequency, int durationMs)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "HZDModManager_Audio");
            Directory.CreateDirectory(tempDir);
            string wavPath = Path.Combine(tempDir, $"{key}_tone.wav");

            if (File.Exists(wavPath))
                return wavPath;

            const int sampleRate = 22050;
            int samples = (int)(sampleRate * durationMs / 1000.0);
            using var fs = new FileStream(wavPath, FileMode.Create, FileAccess.Write);
            using var writer = new BinaryWriter(fs);

            int byteRate = sampleRate * 2;
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + samples * 2);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(sampleRate);
            writer.Write(byteRate);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(samples * 2);

            for (int i = 0; i < samples; i++)
            {
                double t = (double)i / sampleRate;
                double envelope = 1.0 - ((double)i / samples);
                short sample = (short)(Math.Sin(2.0 * Math.PI * frequency * t) * 0.22 * envelope * short.MaxValue);
                writer.Write(sample);
            }

            return wavPath;
        }
    }
}