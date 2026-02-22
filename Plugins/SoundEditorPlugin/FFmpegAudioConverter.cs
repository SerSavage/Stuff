using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Frosty.Core;

namespace SoundEditorPlugin
{
    /// <summary>
    /// Simple ffmpeg wrapper for audio conversion to 16-bit PCM WAV for Frostbite (SoundWave/NewWave).
    /// Mirror of MovieTexturePlugin.FFmpegConverter but audio-only.
    /// </summary>
    public static class FFmpegAudioConverter
    {
        private static string _ffmpegPath;

        /// <summary>
        /// File filter for import dialogs.
        /// </summary>
        public static string InputFileFilter =>
            "All Audio Files (*.wav;*.mp3;*.ogg;*.flac;*.aac;*.wma;*.m4a)|*.wav;*.mp3;*.ogg;*.flac;*.aac;*.wma;*.m4a|" +
            "WAV (*.wav)|*.wav|" +
            "MP3 (*.mp3)|*.mp3|" +
            "Ogg Vorbis (*.ogg)|*.ogg|" +
            "FLAC (*.flac)|*.flac|" +
            "AAC (*.aac;*.m4a)|*.aac;*.m4a|" +
            "All Files (*.*)|*.*";

        /// <summary>
        /// Try to locate ffmpeg.exe in common locations or PATH.
        /// </summary>
        public static string FindFFmpeg()
        {
            if (!string.IsNullOrEmpty(_ffmpegPath) && File.Exists(_ffmpegPath))
                return _ffmpegPath;

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] searchPaths =
            {
                Path.Combine(baseDir, "Plugins", "ffmpeg.exe"),
                Path.Combine(baseDir, "Plugins", "FFmpeg", "ffmpeg.exe"),
                Path.Combine(baseDir, "ffmpeg.exe"),
                Path.Combine(baseDir, "FFmpeg", "ffmpeg.exe"),
                Path.Combine(baseDir, "ThirdParty", "ffmpeg.exe"),
                @"C:\ffmpeg\bin\ffmpeg.exe",
                @"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
                @"C:\Program Files (x86)\ffmpeg\bin\ffmpeg.exe"
            };

            foreach (string path in searchPaths)
            {
                if (File.Exists(path))
                {
                    _ffmpegPath = path;
                    App.Logger?.Log($"[SoundImport] Found ffmpeg at: {path}");
                    return path;
                }
            }

            string pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (string dir in pathEnv.Split(';'))
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    string candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                    if (File.Exists(candidate))
                    {
                        _ffmpegPath = candidate;
                        App.Logger?.Log($"[SoundImport] Found ffmpeg in PATH: {candidate}");
                        return candidate;
                    }
                }
            }

            return null;
        }

        public static bool IsFFmpegAvailable() => FindFFmpeg() != null;

        /// <summary>
        /// Decode-only conversion to 16-bit PCM WAV, preserving the original sample
        /// rate and channel count. No resampling, no normalization, no filtering.
        /// Used to pre-convert non-WAV inputs for dandev-el3, which accepts WAV
        /// reliably but stalls on certain MP3/OGG encodings via its own libmpg123.
        /// </summary>
        public static bool ConvertToWavRaw(
            string inputPath,
            string outputPath,
            Action<string> log = null)
        {
            string ffmpegPath = FindFFmpeg();
            if (ffmpegPath == null) return false;

            try
            {
                string outDir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(outDir))
                    Directory.CreateDirectory(outDir);

                // No -ac, no -ar, no -af — just decode to s16 PCM WAV as-is.
                string args = $"-y -i \"{inputPath}\" -sample_fmt s16 \"{outputPath}\"";
                log?.Invoke($"ffmpeg (raw decode): {args}");

                var psi = new ProcessStartInfo
                {
                    FileName               = ffmpegPath,
                    Arguments              = args,
                    UseShellExecute        = false,
                    RedirectStandardError  = true,
                    RedirectStandardOutput = true,
                    RedirectStandardInput  = true,
                    CreateNoWindow         = true
                };

                string stderrTemp = string.Empty;
                using (var process = Process.Start(psi))
                {
                    var stderrThread = new Thread(() =>
                    {
                        try
                        {
                            var mem = new MemoryStream();
                            process.StandardError.BaseStream.CopyTo(mem);
                            stderrTemp = Encoding.UTF8.GetString(mem.ToArray());
                        }
                        catch { }
                    });
                    // stdout not used but must be drained to prevent deadlock
                    var stdoutThread = new Thread(() =>
                    {
                        try { process.StandardOutput.BaseStream.CopyTo(Stream.Null); } catch { }
                    });

                    stdoutThread.Start();
                    stderrThread.Start();
                    try { process.StandardInput.Close(); } catch { }

                    process.WaitForExit();
                    stdoutThread.Join(5000);
                    stderrThread.Join(5000);

                    if (process.ExitCode != 0)
                    {
                        App.Logger?.LogWarning($"[SoundImport] ffmpeg raw decode failed ({process.ExitCode}): {stderrTemp}");
                        return false;
                    }

                    return File.Exists(outputPath);
                }
            }
            catch (Exception ex)
            {
                App.Logger?.LogWarning($"[SoundImport] ffmpeg raw decode exception: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Convert arbitrary audio file to 16-bit PCM WAV for Frostbite.
        /// If channels/sampleRate are &lt;= 0, original values are kept.
        /// Uses thread-based stdout/stderr reading to prevent deadlocks.
        /// </summary>
        public static bool ConvertToPcmWav(
            string inputPath,
            string outputPath,
            int targetChannels = 1,
            int targetSampleRate = 24000,
            Action<string> log = null)
        {
            string ffmpegPath = FindFFmpeg();
            if (ffmpegPath == null)
            {
                App.Logger?.LogError("[SoundImport] ffmpeg not found. Place ffmpeg.exe next to FrostyEditor.exe or in Plugins/FFmpeg.");
                return false;
            }

            try
            {
                string outDir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(outDir))
                    Directory.CreateDirectory(outDir);

                string args = $"-y -i \"{inputPath}\" ";

                if (targetChannels > 0)
                    args += $"-ac {targetChannels} ";
                if (targetSampleRate > 0)
                    args += $"-ar {targetSampleRate} ";

                // Always 16-bit PCM for Frostbite
                args += "-sample_fmt s16 ";

                // Light normalization so volumes are consistent but not clipped.
                args += "-af \"loudnorm=I=-18:TP=-1.5:LRA=11\" ";

                args += $"\"{outputPath}\"";

                log?.Invoke($"ffmpeg args: {args}");
                App.Logger?.Log($"[SoundImport] ffmpeg command: {args}");

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    RedirectStandardInput = true,
                    CreateNoWindow = true
                };

                // Use threads to read both streams simultaneously.
                // Sequential ReadToEnd() on both streams can deadlock when one
                // stream's OS buffer fills while we are blocked reading the other.
                string stdoutTemp = string.Empty;
                string stderrTemp = string.Empty;

                using (var process = Process.Start(psi))
                {
                    var stdoutThread = new Thread(() =>
                    {
                        try
                        {
                            var mem = new MemoryStream();
                            process.StandardOutput.BaseStream.CopyTo(mem);
                            stdoutTemp = Encoding.UTF8.GetString(mem.ToArray());
                        }
                        catch { }
                    });
                    var stderrThread = new Thread(() =>
                    {
                        try
                        {
                            var mem = new MemoryStream();
                            process.StandardError.BaseStream.CopyTo(mem);
                            stderrTemp = Encoding.UTF8.GetString(mem.ToArray());
                        }
                        catch { }
                    });

                    stdoutThread.Start();
                    stderrThread.Start();

                    // Close stdin so ffmpeg doesn't wait for input.
                    try { process.StandardInput.Close(); } catch { }

                    process.WaitForExit();

                    stdoutThread.Join(5000);
                    stderrThread.Join(5000);

                    if (process.ExitCode != 0)
                    {
                        App.Logger?.LogError($"[SoundImport] ffmpeg failed ({process.ExitCode}): {stderrTemp}");
                        log?.Invoke(stderrTemp);
                        return false;
                    }

                    App.Logger?.Log("[SoundImport] ffmpeg conversion OK.");
                    return File.Exists(outputPath);
                }
            }
            catch (Exception ex)
            {
                App.Logger?.LogError($"[SoundImport] ffmpeg conversion exception: {ex.Message}");
                return false;
            }
        }
    }
}
