using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Frosty.Core;

namespace SoundEditorPlugin
{
    /// <summary>
    /// EALayer3 encoding via dandev-el3.exe (DanDev - https://ealayer3.dandev.uk/).
    /// Produces smaller chunks than PCM16Big; use when available for smaller mod sizes.
    /// </summary>
    public static class EALayer3Encoder
    {
        private static string _encoderPath;

        /// <summary>
        /// Try to locate dandev-el3.exe in common locations or PATH.
        /// </summary>
        public static string FindEncoder()
        {
            if (!string.IsNullOrEmpty(_encoderPath) && File.Exists(_encoderPath))
                return _encoderPath;

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] searchPaths =
            {
                Path.Combine(baseDir, "dandev-el3.exe"),
                Path.Combine(baseDir, "Plugins", "dandev-el3.exe"),
                Path.Combine(baseDir, "Plugins", "EALayer3", "dandev-el3.exe"),
                Path.Combine(baseDir, "ThirdParty", "dandev-el3.exe"),
            };

            foreach (string path in searchPaths)
            {
                if (File.Exists(path))
                {
                    _encoderPath = path;
                    App.Logger?.Log($"[SoundImport] Found dandev-el3 at: {path}");
                    return path;
                }
            }

            string pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (string dir in pathEnv.Split(';'))
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    string candidate = Path.Combine(dir.Trim(), "dandev-el3.exe");
                    if (File.Exists(candidate))
                    {
                        _encoderPath = candidate;
                        App.Logger?.Log($"[SoundImport] Found dandev-el3 in PATH: {candidate}");
                        return candidate;
                    }
                }
            }

            return null;
        }

        public static bool IsAvailable() => FindEncoder() != null;

        /// <summary>
        /// Encode an audio file to EALayer3 chunk format using dandev-el3.exe.
        /// Non-WAV inputs are pre-converted to WAV via ffmpeg first — dandev-el3
        /// uses libmpg123 to decode MP3 internally but certain MP3 encodings cause
        /// it to stall indefinitely. Giving it clean PCM WAV is always reliable.
        /// </summary>
        /// <param name="inputPath">Full path to source audio (e.g. .mp3, .wav).</param>
        /// <param name="log">Optional log callback.</param>
        /// <returns>Chunk bytes (starts with 0x48) or null if encoding failed or encoder not found.</returns>
        public static byte[] EncodeToEALayer3(string inputPath, Action<string> log = null)
        {
            string exePath = FindEncoder();
            if (exePath == null)
            {
                log?.Invoke("dandev-el3.exe not found. Install from https://ealayer3.dandev.uk/");
                return null;
            }

            if (!File.Exists(inputPath))
            {
                log?.Invoke("Input file not found: " + inputPath);
                return null;
            }

            // ── Pre-convert to a clean MP3 for dandev-el3 ────────────────────────────
            // dandev-el3 uses libmpg123 internally to decode its input.
            // It was designed to accept MP3 files — NOT WAV files.
            // Every WAV approach (mono, stereo, hand-crafted header) produces
            // FrameCount: 0 because dandev-el3's WAV path is broken/unsupported
            // in this build.
            //
            // The correct approach (matching the original bf2-sound-import plugin):
            //   1. Use ffmpeg to transcode the input to a standard MP3
            //      (44100 Hz, mono, 128kbps CBR — reliable libmpg123 decode)
            //   2. Pass that temp MP3 to dandev-el3
            //
            // Why 44100 Hz mono CBR?
            //   • libmpg123 in dandev-el3 stalls on certain MP3 encodings (VBR,
            //     joint stereo, non-standard rates). CBR mono at 44100 Hz is the
            //     most universally-decodable MP3 format.
            //   • dandev-el3 itself determines the output sample rate from the
            //     Frostbite asset metadata, not from the input MP3 sample rate.
            string actualInputPath = inputPath;
            string tempMp3ForEl3   = null;

            string ffmpegExe = FFmpegAudioConverter.FindFFmpeg();
            if (ffmpegExe != null)
            {
                tempMp3ForEl3 = Path.Combine(Path.GetTempPath(),
                    "frosty_el3_input_" + Guid.NewGuid().ToString("N") + ".mp3");
                try
                {
                    log?.Invoke("Pre-converting to MP3 for dandev-el3 (ffmpeg)...");
                    App.Logger?.Log($"[SoundImport] EALayer3: transcoding '{Path.GetFileName(inputPath)}' → mono 44100 Hz CBR MP3...");

                    // -ac 1        → mono  (avoids joint-stereo libmpg123 stall)
                    // -ar 44100    → 44100 Hz (standard; avoids 48kHz decode issues)
                    // -b:a 128k    → 128 kbps CBR (most compatible with libmpg123)
                    // -codec:a libmp3lame → explicit MP3 encoder
                    // No filters — clean decode only
                    string mp3Args = $"-y -i \"{inputPath}\" -ac 1 -ar 44100 -b:a 128k -codec:a libmp3lame \"{tempMp3ForEl3}\"";
                    App.Logger?.Log($"[SoundImport] EALayer3 mp3-transcode: ffmpeg {mp3Args}");

                    bool ok = RunFfmpegSimple(ffmpegExe, mp3Args);

                    if (ok && File.Exists(tempMp3ForEl3) && new FileInfo(tempMp3ForEl3).Length > 0)
                    {
                        long mp3Size = new FileInfo(tempMp3ForEl3).Length;
                        actualInputPath = tempMp3ForEl3;
                        App.Logger?.Log($"[SoundImport] EALayer3: temp MP3 written ({mp3Size / 1024.0:F1} KB) → feeding dandev-el3");
                    }
                    else
                    {
                        try { if (File.Exists(tempMp3ForEl3)) File.Delete(tempMp3ForEl3); } catch { }
                        App.Logger?.LogWarning("[SoundImport] EALayer3: MP3 transcode failed — trying original input file.");
                        tempMp3ForEl3 = null;
                    }
                }
                catch (Exception ex)
                {
                    try { if (tempMp3ForEl3 != null && File.Exists(tempMp3ForEl3)) File.Delete(tempMp3ForEl3); } catch { }
                    App.Logger?.LogWarning($"[SoundImport] EALayer3: MP3 transcode exception: {ex.Message} — trying original.");
                    tempMp3ForEl3 = null;
                }
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "frosty_el3_" + Guid.NewGuid().ToString("N"));
            string tempOut = Path.Combine(tempDir, "out.bin");
            try
            {
                Directory.CreateDirectory(tempDir);
                string args = EscapePathArgument(actualInputPath) + " -o " + EscapePathArgument(tempOut);
                log?.Invoke("Running: dandev-el3.exe " + args);
                App.Logger?.Log($"[SoundImport] EALayer3 encode: dandev-el3.exe {args}");

                // Ensure working directory is where dandev-el3.exe is located (so it can find libmpg123-0.dll)
                string exeDir = Path.GetDirectoryName(exePath);
                if (string.IsNullOrEmpty(exeDir))
                    exeDir = AppDomain.CurrentDomain.BaseDirectory;

                // Verify libmpg123-0.dll exists in the same directory (common dependency issue)
                string expectedDll = Path.Combine(exeDir, "libmpg123-0.dll");
                if (!File.Exists(expectedDll))
                {
                    App.Logger?.LogWarning($"[SoundImport] libmpg123-0.dll not found in {exeDir}. dandev-el3 may fail.");
                    log?.Invoke($"Warning: libmpg123-0.dll not found next to dandev-el3.exe");
                }
                else
                {
                    App.Logger?.Log($"[SoundImport] Found libmpg123-0.dll at: {expectedDll}");
                }

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                    CreateNoWindow = true,
                    WorkingDirectory = exeDir
                };

                App.Logger?.Log($"[SoundImport] Running dandev-el3 from working directory: {exeDir}");

                // Use thread-based reading like ExternalTool to avoid deadlocks
                string stdoutTemp = string.Empty;
                string stderrTemp = string.Empty;
                Exception stdoutEx = null;
                Exception stderrEx = null;

                using (var process = Process.Start(psi))
                {
                    // Read stdout/stderr in separate threads (prevents deadlock if one buffer fills)
                    var stdoutThread = new Thread(() =>
                    {
                        try
                        {
                            var memory = new MemoryStream();
                            process.StandardOutput.BaseStream.CopyTo(memory);
                            var bytes = new byte[memory.Position];
                            memory.Seek(0, SeekOrigin.Begin);
                            memory.Read(bytes, 0, bytes.Length);
                            stdoutTemp = Encoding.UTF8.GetString(bytes);
                        }
                        catch (Exception ex)
                        {
                            stdoutEx = ex;
                        }
                    });
                    var stderrThread = new Thread(() =>
                    {
                        try
                        {
                            var memory = new MemoryStream();
                            process.StandardError.BaseStream.CopyTo(memory);
                            var bytes = new byte[memory.Position];
                            memory.Seek(0, SeekOrigin.Begin);
                            memory.Read(bytes, 0, bytes.Length);
                            stderrTemp = Encoding.UTF8.GetString(bytes);
                        }
                        catch (Exception ex)
                        {
                            stderrEx = ex;
                        }
                    });

                    stdoutThread.Start();
                    stderrThread.Start();

                    // Close stdin immediately so process doesn't wait for input
                    try { process.StandardInput.Close(); } catch { }

                    // Wait for process with timeout (2 minutes max)
                    const int timeoutMs = 120000;
                    if (!process.WaitForExit(timeoutMs))
                    {
                        try
                        {
                            process.Kill();
                            App.Logger?.LogError("[SoundImport] dandev-el3 timed out after 2 minutes, killed.");
                            log?.Invoke("dandev-el3 timed out. Falling back to ffmpeg.");
                        }
                        catch { }
                        return null;
                    }

                    // Wait for read threads to finish (with timeout)
                    if (!stdoutThread.Join(5000) || !stderrThread.Join(5000))
                    {
                        App.Logger?.LogWarning("[SoundImport] dandev-el3 stdout/stderr read threads did not finish.");
                    }

                    if (stdoutEx != null || stderrEx != null)
                    {
                        App.Logger?.LogError($"[SoundImport] dandev-el3 read error: stdout={stdoutEx?.Message}, stderr={stderrEx?.Message}");
                    }

                    int exitCode = process.ExitCode;
                    if (exitCode != 0)
                    {
                        App.Logger?.LogError($"[SoundImport] dandev-el3 failed (exit {exitCode}): {stderrTemp}");
                        if (!string.IsNullOrEmpty(stdoutTemp))
                            App.Logger?.Log($"[SoundImport] dandev-el3 stdout: {stdoutTemp}");
                        log?.Invoke($"dandev-el3 failed (exit {exitCode}): {stderrTemp}");
                        return null;
                    }
                }

                string stdout = stdoutTemp;
                string stderr = stderrTemp;

                // Log stdout for debugging (dandev-el3 may output chunk size info)
                if (!string.IsNullOrEmpty(stdout))
                {
                    App.Logger?.Log($"[SoundImport] dandev-el3 stdout: {stdout}");
                }

                if (!File.Exists(tempOut))
                {
                    App.Logger?.LogError("[SoundImport] dandev-el3 did not produce output file.");
                    log?.Invoke("dandev-el3 did not produce output file.");
                    return null;
                }

                byte[] chunk;
                using (var fs = new FileStream(tempOut, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new BinaryReader(fs))
                {
                    chunk = reader.ReadBytes((int)fs.Length);
                }

                if (chunk.Length > 0 && chunk[0] == 0x48)
                {
                    App.Logger?.Log($"[SoundImport] EALayer3 encode OK, chunk size {chunk.Length} bytes");
                    return chunk;
                }

                App.Logger?.LogWarning("[SoundImport] dandev-el3 output does not look like EALayer3 chunk (expected 0x48).");
                return null;
            }
            catch (Exception ex)
            {
                App.Logger?.LogError($"[SoundImport] EALayer3 encode exception: {ex.Message}");
                log?.Invoke("Exception: " + ex.Message);
                return null;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempOut)) File.Delete(tempOut);
                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, false);
                    if (tempMp3ForEl3 != null && File.Exists(tempMp3ForEl3)) File.Delete(tempMp3ForEl3);
                }
                catch { }
            }
        }

        /// <summary>
        /// Run ffmpeg with the given args, drain stdout/stderr to prevent deadlock,
        /// return true if exit code is 0. Used for the dandev-el3 WAV pre-conversion
        /// where we need a filter-free invocation that ConvertToPcmWav doesn't offer.
        /// </summary>
        private static bool RunFfmpegSimple(string ffmpegPath, string args)
        {
            var psi = new ProcessStartInfo
            {
                FileName               = ffmpegPath,
                Arguments              = args,
                UseShellExecute        = false,
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                RedirectStandardInput  = true,
                CreateNoWindow         = true
            };

            string stderrCapture = string.Empty;
            using (var process = Process.Start(psi))
            {
                // Drain both streams on background threads to prevent OS buffer deadlock.
                var outThread = new Thread(() =>
                {
                    try { process.StandardOutput.BaseStream.CopyTo(Stream.Null); } catch { }
                });
                var errThread = new Thread(() =>
                {
                    try
                    {
                        var mem = new MemoryStream();
                        process.StandardError.BaseStream.CopyTo(mem);
                        stderrCapture = Encoding.UTF8.GetString(mem.ToArray());
                    }
                    catch { }
                });
                outThread.Start();
                errThread.Start();
                try { process.StandardInput.Close(); } catch { }

                process.WaitForExit();
                outThread.Join(5000);
                errThread.Join(5000);

                if (process.ExitCode != 0)
                {
                    App.Logger?.LogWarning($"[SoundImport] ffmpeg pre-conv failed ({process.ExitCode}): {stderrCapture?.Trim()}");
                    return false;
                }
                return true;
            }
        }

        private static string EscapePathArgument(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            string value = Regex.Replace(path, @"(\\*)" + "\"", @"$1\$0");
            if (Regex.IsMatch(path, @"\s"))
                value = "\"" + value + "\"";
            return value;
        }
    }
}
