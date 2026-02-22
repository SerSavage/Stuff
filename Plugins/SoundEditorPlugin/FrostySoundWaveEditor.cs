using System;
using System.Collections.Generic;
using FrostySdk.Interfaces;
using System.Windows;
using FrostySdk.IO;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using FrostySdk;
using FrostySdk.Managers;
using FrostySdk.Ebx;
using WaveFormRendererLib;
using System.Drawing.Imaging;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using NAudio.Wave;
using Frosty.Core.Controls;
using Frosty.Core;
using Frosty.Core.Windows;
using Frosty.Controls;
using Microsoft.Win32;

namespace SoundEditorPlugin
{
    public class FrostySoundWaveEditor : FrostySoundDataEditor
    {
        public FrostySoundWaveEditor()
            : base(null)
        {
        }

        public FrostySoundWaveEditor(ILogger inLogger) 
            : base(inLogger)
        {
        }

        /// <summary>
        /// Encode a single audio file to chunk format (EALayer3 preferred, ffmpeg fallback).
        /// </summary>
        private static byte[] EncodeAudioFile(string inputPath, Action<string> updateProgress, out int totalSamples)
        {
            totalSamples = 0;
            byte[] resultBuf = null;

            // Try EALayer3 first (smaller mod size)
            if (EALayer3Encoder.IsAvailable())
            {
                updateProgress?.Invoke("Encoding with EALayer3 (dandev-el3)...");
                resultBuf = EALayer3Encoder.EncodeToEALayer3(inputPath, msg => App.Logger?.Log($"[SoundImport] {msg}"));
                if (resultBuf != null)
                {
                    App.Logger?.Log($"[SoundImport] Using EALayer3 chunk: {resultBuf.Length} bytes");
                    return resultBuf;
                }
            }

            // Fallback to ffmpeg → PCM16Big
            if (!FFmpegAudioConverter.IsFFmpegAvailable())
                return null;

            string tempWavPath = Path.Combine(Path.GetTempPath(), "frosty_soundimport_" + Guid.NewGuid().ToString("N") + ".wav");
            try
            {
                updateProgress?.Invoke("Converting source audio to PCM WAV...");
                App.Logger?.Log($"[SoundImport] Converting {inputPath} to PCM WAV (ffmpeg)...");

                bool converted = FFmpegAudioConverter.ConvertToPcmWav(
                    inputPath,
                    tempWavPath,
                    targetChannels: 1,
                    targetSampleRate: 24000,
                    log: msg => App.Logger?.Log($"[SoundImport] {msg}"));

                if (!converted || !File.Exists(tempWavPath))
                    return null;

                updateProgress?.Invoke("Packing into Frostbite sound chunk...");
                App.Logger?.Log($"[SoundImport] Packing into Frostbite PCM16Big...");

                using (var waveReader = new WaveFileReader(tempWavPath))
                using (var writer = new NativeWriter(new MemoryStream()))
                {
                    totalSamples = 0;
                    writer.Write(0x4800000c, Endian.Big);
                    writer.Write((byte)0x12);
                    writer.Write((byte)((waveReader.WaveFormat.Channels - 1) << 2));
                    writer.Write((ushort)(waveReader.WaveFormat.SampleRate), Endian.Big);
                    long pos = writer.Position;
                    writer.Write(0x40000000, Endian.Big);

                    while (waveReader.Position < waveReader.Length)
                    {
                        int bufLength = 0x2600 * 2 * waveReader.WaveFormat.Channels;
                        if (totalSamples + 0x2600 > 0x00ffffff)
                        {
                            App.Logger?.LogWarning("[SoundImport] Audio exceeds 0x00ffffff sample limit per chunk. Truncating.");
                            break;
                        }
                        byte[] buf = new byte[bufLength];
                        int actualRead = waveReader.Read(buf, 0, bufLength);
                        if (actualRead == 0) break;
                        writer.Write((actualRead + 8) | 0x44000000, Endian.Big);
                        writer.Write(((actualRead / waveReader.WaveFormat.Channels) / 2), Endian.Big);
                        for (int i = 0; i < actualRead / 2; i++)
                        {
                            short s = BitConverter.ToInt16(buf, i * 2);
                            writer.Write(s, Endian.Big);
                        }
                        totalSamples += ((actualRead / waveReader.WaveFormat.Channels) / 2);
                    }
                    writer.Write(0x45000004, Endian.Big);
                    writer.Position = pos;
                    writer.Write(totalSamples | 0x40000000, Endian.Big);
                    resultBuf = writer.ToByteArray();
                    App.Logger?.Log($"[SoundImport] Prepared PCM16Big chunk: {resultBuf.Length} bytes");
                }
            }
            finally
            {
                try { if (File.Exists(tempWavPath)) File.Delete(tempWavPath); } catch { }
            }

            return resultBuf;
        }

        /// <summary>
        /// Import audio into a specific variation (chunk update + metadata).
        /// </summary>
        private static void ImportIntoVariation(dynamic soundWave, int variationIndex, byte[] chunkData, Action<string> log)
        {
            if (variationIndex < 0 || variationIndex >= (int)soundWave.RuntimeVariations.Count)
                throw new Exception($"Variation index {variationIndex} is out of range.");

            dynamic variation = soundWave.RuntimeVariations[variationIndex];
            int chunkIndex = (int)variation.ChunkIndex;
            if (chunkIndex < 0 || chunkIndex >= (int)soundWave.Chunks.Count)
                throw new Exception($"Variation points to invalid ChunkIndex {chunkIndex}.");

            dynamic soundDataChunk = soundWave.Chunks[chunkIndex];
            Guid targetChunkId = soundDataChunk.ChunkId;
            ChunkAssetEntry chunkEntry = App.AssetManager.GetChunkEntry(targetChunkId);
            if (chunkEntry == null)
                throw new Exception($"Chunk {targetChunkId} not found in asset manager.");

            // If multiple variations share the same chunk, splice the new data
            int[] variationsPerChunk = new int[(int)soundWave.Chunks.Count];
            foreach (var rtVariation in soundWave.RuntimeVariations)
                variationsPerChunk[(int)rtVariation.ChunkIndex]++;

            byte[] finalChunkData = chunkData;
            if (variationsPerChunk[chunkIndex] > 1)
            {
                using (NativeReader chunkReader = new NativeReader(App.AssetManager.GetChunk(chunkEntry)))
                {
                    IEnumerable<byte> buf;
                    if ((int)variation.SegmentCount == (int)soundWave.Segments.Count)
                        buf = chunkReader.ReadToEnd();
                    else
                    {
                        buf = (int)variation.FirstSegmentIndex != 0
                            ? chunkReader.ReadBytes((int)soundWave.Segments[(int)variation.FirstSegmentIndex].SamplesOffset).Concat(chunkData)
                            : chunkData;

                        if ((int)variation.FirstSegmentIndex + (int)variation.SegmentCount < (int)soundWave.Segments.Count)
                        {
                            chunkReader.Position = soundWave.Segments[(int)variation.FirstSegmentIndex + (int)variation.SegmentCount].SamplesOffset;
                            buf = buf.Concat(chunkReader.ReadToEnd());
                            int oldSize = (int)soundWave.Segments[(int)variation.FirstSegmentIndex + (int)variation.SegmentCount].SamplesOffset
                                          - (int)soundWave.Segments[(int)variation.FirstSegmentIndex].SamplesOffset;
                            int sizeDiff = chunkData.Length - oldSize;
                            for (int i = (int)variation.FirstSegmentIndex + 1; i < (int)soundWave.Segments.Count; i++)
                            {
                                if ((int)soundWave.Segments[i].SamplesOffset == 0) break;
                                soundWave.Segments[i].SamplesOffset += sizeDiff;
                            }
                        }
                    }
                    finalChunkData = buf.ToArray();
                }
            }

            log?.Invoke($"Updating variation #{variationIndex} (ChunkIndex={chunkIndex})");
            App.AssetManager.ModifyChunk(chunkEntry.Id, finalChunkData);
            soundDataChunk.ChunkSize = (uint)finalChunkData.Length;

            // Update metadata
            soundWave.Seekable = false;
            if ((int)variation.FirstSegmentIndex < (int)soundWave.Segments.Count)
                soundWave.Segments[(int)variation.FirstSegmentIndex].SeekTableOffset = 4294967295;
            variation.SegmentCount = (byte)1;
            variation.FirstLoopSegmentIndex = (byte)0;
            variation.LastLoopSegmentIndex = (byte)0;
        }

        // Supported audio extensions for folder scanning
        private static readonly string[] SupportedAudioExtensions =
            { ".wav", ".mp3", ".ogg", ".flac", ".aac", ".wma", ".m4a" };

        /// <summary>
        /// Shared encoder check — returns false and shows a message if no encoder is available.
        /// </summary>
        private static bool CheckEncoderAvailable()
        {
            if (EALayer3Encoder.IsAvailable() || FFmpegAudioConverter.IsFFmpegAvailable())
                return true;

            FrostyMessageBox.Show(
                "No encoder found.\n\n" +
                "For smaller mod size (EALayer3):\n" +
                "  Install dandev-el3 from https://ealayer3.dandev.uk/\n" +
                "  Place dandev-el3.exe + libmpg123-0.dll in the Frosty Editor folder.\n\n" +
                "Or use ffmpeg (PCM16Big):\n" +
                "  Download from https://ffmpeg.org/download.html\n" +
                "  Place ffmpeg.exe in the Frosty Editor or Plugins folder (or PATH).",
                "Sound Import",
                MessageBoxButton.OK);
            App.Logger?.LogError("[SoundImport] Neither dandev-el3 nor ffmpeg found.");
            return false;
        }

        /// <summary>
        /// Core batch encode + import routine shared by both toolbar buttons.
        /// inputFiles is already validated and trimmed to fit maxVariations before calling.
        /// </summary>
        private void RunBatchImport(string[] inputFiles, int maxVariations)
        {
            dynamic soundWave = RootObject;
            int filesToImport = Math.Min(inputFiles.Length, maxVariations);
            var errors = new List<Exception>();
            var encodedFiles = new List<(int variationIndex, byte[] chunkData, string fileName)>();

            // ── Phase 1: encode all files inside the task window (background thread) ──
            FrostyTaskWindow.Show(
                "Import Sound",
                $"Encoding track 1/{filesToImport}...",
                (task) =>
                {
                    for (int i = 0; i < filesToImport; i++)
                    {
                        string inputPath = inputFiles[i];
                        string shortName = Path.GetFileName(inputPath);
                        task.Update(
                            $"Encoding track {i + 1}/{filesToImport}: {shortName}",
                            (i * 100.0) / filesToImport);

                        try
                        {
                            int totalSamples;
                            byte[] chunkData = EncodeAudioFile(
                                inputPath,
                                msg => task.Update(msg),
                                out totalSamples);

                            if (chunkData == null)
                            {
                                errors.Add(new Exception($"Failed to encode: {shortName}"));
                                App.Logger?.LogWarning($"[SoundImport] Skipping track {i + 1} ({shortName}) — encode returned null.");
                                continue;
                            }

                            encodedFiles.Add((i, chunkData, shortName));
                            App.Logger?.Log($"[SoundImport] Track {i + 1}/{filesToImport} encoded: {shortName} ({chunkData.Length / 1024.0:F1} KB)");
                        }
                        catch (Exception ex)
                        {
                            errors.Add(new Exception($"Error encoding {shortName}: {ex.Message}"));
                            App.Logger?.LogError($"[SoundImport] Exception encoding track {i + 1} ({shortName}): {ex.Message}");
                        }
                    }
                });

            // ── Phase 2: write encoded chunks into the asset (UI thread) ──
            try
            {
                int successCount = 0;
                foreach (var (variationIndex, chunkData, fileName) in encodedFiles)
                {
                    try
                    {
                        ImportIntoVariation(
                            soundWave,
                            variationIndex,
                            chunkData,
                            (Action<string>)(msg => App.Logger?.Log($"[SoundImport] {msg}")));

                        App.Logger?.Log(
                            $"[SoundImport] ✓ Imported '{fileName}' → variation #{variationIndex} ({chunkData.Length / 1024.0:F1} KB)");
                        successCount++;
                    }
                    catch (Exception ex)
                    {
                        errors.Add(new Exception($"Failed to import '{fileName}': {ex.Message}"));
                        App.Logger?.LogError($"[SoundImport] Failed to write variation #{variationIndex} ('{fileName}'): {ex.Message}");
                    }
                }

                App.AssetManager.ModifyEbx(AssetEntry.Name, asset);
                InvokeOnAssetModified();

                if (errors.Count > 0)
                {
                    string errorSummary = string.Join("\n", errors.Take(20).Select(e => "• " + e.Message));
                    if (errors.Count > 20)
                        errorSummary += $"\n…and {errors.Count - 20} more (see log)";

                    FrostyMessageBox.Show(
                        $"Imported {successCount}/{filesToImport} track(s).\n\nErrors:\n{errorSummary}",
                        "Sound Import",
                        MessageBoxButton.OK);
                }
                else
                {
                    App.Logger?.Log($"[SoundImport] ✓ Successfully imported all {successCount} track(s).");
                }
            }
            catch (Exception ex)
            {
                App.Logger?.LogError($"[SoundImport] Fatal error during import finalisation: {ex.Message}");
                FrostyMessageBox.Show(
                    "Sound import failed during finalisation:\n\n" + ex.Message,
                    "Sound Import Error",
                    MessageBoxButton.OK);
            }
        }

        public override List<ToolbarItem> RegisterToolbarItems()
        {
            return new List<ToolbarItem>
            {
                // ── Button 1: pick individual files (original behaviour, unchanged) ──
                new ToolbarItem("Import", "Import selected file(s) into variation(s)", "", new RelayCommand((o) =>
                {
                    if (!CheckEncoderAvailable()) return;

                    FrostyOpenFileDialog ofd = new FrostyOpenFileDialog(
                        "Import Sound",
                        FFmpegAudioConverter.InputFileFilter,
                        "Sound");
                    ofd.Multiselect = true;
                    if (!ofd.ShowDialog()) return;

                    string[] inputFiles = ofd.FileNames;
                    if (inputFiles == null || inputFiles.Length == 0) return;

                    dynamic soundWave = RootObject;
                    if (soundWave.Chunks == null || (int)soundWave.Chunks.Count == 0)
                    {
                        FrostyMessageBox.Show("SoundWave has no chunks.", "Sound Import Error", MessageBoxButton.OK);
                        return;
                    }
                    if (soundWave.RuntimeVariations == null || (int)soundWave.RuntimeVariations.Count == 0)
                    {
                        FrostyMessageBox.Show("SoundWave has no runtime variations.", "Sound Import Error", MessageBoxButton.OK);
                        return;
                    }

                    int maxVariations = (int)soundWave.RuntimeVariations.Count;
                    if (inputFiles.Length > maxVariations)
                    {
                        FrostyMessageBox.Show(
                            $"Selected {inputFiles.Length} files but this SoundWave only has {maxVariations} variation(s).\n" +
                            $"Only the first {maxVariations} file(s) will be imported.",
                            "Sound Import",
                            MessageBoxButton.OK);
                    }

                    RunBatchImport(inputFiles, maxVariations);
                })),

                // ── Button 2: point at a folder — imports ALL tracks in one shot ──
                new ToolbarItem("Import All", "Import all tracks from a folder (maps files → variations in order)", "", new RelayCommand((o) =>
                {
                    if (!CheckEncoderAvailable()) return;

                    dynamic soundWave = RootObject;
                    if (soundWave.Chunks == null || (int)soundWave.Chunks.Count == 0)
                    {
                        FrostyMessageBox.Show("SoundWave has no chunks.", "Sound Import Error", MessageBoxButton.OK);
                        return;
                    }
                    if (soundWave.RuntimeVariations == null || (int)soundWave.RuntimeVariations.Count == 0)
                    {
                        FrostyMessageBox.Show("SoundWave has no runtime variations.", "Sound Import Error", MessageBoxButton.OK);
                        return;
                    }

                    int maxVariations = (int)soundWave.RuntimeVariations.Count;

                    // ── Folder picker via OpenFileDialog (WPF-native, no WinForms reference needed) ──
                    // Standard trick: set ValidateNames+CheckFileExists = false and append a dummy
                    // filename so the dialog accepts a folder path as the "selected file".
                    string selectedFolder = null;
                    var folderDlg = new OpenFileDialog
                    {
                        Title           = $"Select folder containing audio files (variations 0–{maxVariations - 1})",
                        Filter          = "Folder|*.none_placeholder",
                        CheckFileExists = false,
                        CheckPathExists = true,
                        ValidateNames   = false,
                        FileName        = "Select this folder"
                    };

                    if (folderDlg.ShowDialog() != true) return;

                    // Strip the dummy filename — we only want the directory
                    selectedFolder = Path.GetDirectoryName(folderDlg.FileName);
                    if (string.IsNullOrEmpty(selectedFolder) || !Directory.Exists(selectedFolder)) return;

                    // ── Collect + sort audio files ──
                    string[] allFiles = Directory
                        .GetFiles(selectedFolder)
                        .Where(f => SupportedAudioExtensions.Contains(
                            Path.GetExtension(f).ToLowerInvariant()))
                        .OrderBy(f => NaturalSortKey(Path.GetFileNameWithoutExtension(f)))
                        .ToArray();

                    if (allFiles.Length == 0)
                    {
                        FrostyMessageBox.Show(
                            $"No supported audio files found in:\n{selectedFolder}\n\n" +
                            $"Supported: {string.Join(", ", SupportedAudioExtensions)}",
                            "Sound Import",
                            MessageBoxButton.OK);
                        return;
                    }

                    // ── Warn if counts mismatch ──
                    if (allFiles.Length != maxVariations)
                    {
                        string mismatchMsg = allFiles.Length > maxVariations
                            ? $"Found {allFiles.Length} files but SoundWave only has {maxVariations} variation(s).\n" +
                              $"The last {allFiles.Length - maxVariations} file(s) will be skipped."
                            : $"Found {allFiles.Length} files for {maxVariations} variation(s).\n" +
                              $"Variations {allFiles.Length}–{maxVariations - 1} will not be updated.";

                        MessageBoxResult confirm = System.Windows.MessageBox.Show(
                            mismatchMsg + "\n\nContinue?",
                            "Sound Import — Count Mismatch",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Warning);

                        if (confirm != MessageBoxResult.Yes) return;
                    }

                    App.Logger?.Log($"[SoundImport] Import All: {allFiles.Length} file(s) from '{selectedFolder}' → {maxVariations} variation(s).");
                    RunBatchImport(allFiles, maxVariations);
                })),

                // ── Button 3: encode ONE file — import into selected variation(s) or all ──
                new ToolbarItem("1OverAll", "Encode one audio file → import into selected track(s), or ALL if every track is selected", "", new RelayCommand((o) =>
                {
                    if (!CheckEncoderAvailable()) return;

                    dynamic soundWave = RootObject;
                    if (soundWave.Chunks == null || (int)soundWave.Chunks.Count == 0)
                    {
                        FrostyMessageBox.Show("SoundWave has no chunks.", "Sound Import Error", MessageBoxButton.OK);
                        return;
                    }
                    if (soundWave.RuntimeVariations == null || (int)soundWave.RuntimeVariations.Count == 0)
                    {
                        FrostyMessageBox.Show("SoundWave has no runtime variations.", "Sound Import Error", MessageBoxButton.OK);
                        return;
                    }

                    int maxVariations = (int)soundWave.RuntimeVariations.Count;

                    // ── Read which variation indices are currently selected in the ListView ──
                    // GetTemplateChild("PART_TracksListBox") is protected on FrameworkElement,
                    // accessible from this subclass. TracksList is the public ObservableCollection
                    // bound to that ListView — IndexOf maps SoundDataTrack → variation index.
                    List<int> selectedIndices = new List<int>();
                    var lv = GetTemplateChild("PART_TracksListBox") as System.Windows.Controls.ListView;
                    if (lv != null && lv.SelectedItems.Count > 0)
                    {
                        foreach (var item in lv.SelectedItems)
                        {
                            int idx = TracksList.IndexOf(item as SoundDataTrack);
                            if (idx >= 0) selectedIndices.Add(idx);
                        }
                        selectedIndices.Sort();
                    }

                    // Fall back to all if nothing is explicitly selected
                    bool allSelected = selectedIndices.Count == 0 || selectedIndices.Count == maxVariations;
                    if (allSelected)
                        selectedIndices = Enumerable.Range(0, maxVariations).ToList();

                    string scopeDesc = allSelected
                        ? $"ALL {maxVariations} variation(s)"
                        : selectedIndices.Count == 1
                            ? $"variation #{selectedIndices[0]} (Track #{selectedIndices[0] + 1}) only"
                            : $"{selectedIndices.Count} selected variation(s): #{string.Join(", #", selectedIndices)}";

                    // ── Pick exactly one file ──
                    var ofd = new OpenFileDialog
                    {
                        Title       = $"Select one audio file to import into {scopeDesc}",
                        Filter      = FFmpegAudioConverter.InputFileFilter,
                        Multiselect = false
                    };
                    if (ofd.ShowDialog() != true) return;
                    string inputPath = ofd.FileName;

                    // ── Confirm ──
                    MessageBoxResult confirm = System.Windows.MessageBox.Show(
                        $"Import:\n  {Path.GetFileName(inputPath)}\n\nInto: {scopeDesc}\n\n" +
                        (allSelected ? "Every track in this SoundWave will sound identical.\n\n" : "") +
                        "Continue?",
                        "1OverAll — Confirm",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (confirm != MessageBoxResult.Yes) return;

                    // ── Encode the single file once ──
                    byte[] chunkData = null;
                    FrostyTaskWindow.Show("1OverAll — Encoding", "Encoding audio file...", (task) =>
                    {
                        try
                        {
                            int totalSamples;
                            chunkData = EncodeAudioFile(inputPath, msg => task.Update(msg), out totalSamples);
                        }
                        catch (Exception ex)
                        {
                            App.Logger?.LogError($"[SoundImport] 1OverAll encode exception: {ex.Message}");
                        }
                    });

                    if (chunkData == null)
                    {
                        FrostyMessageBox.Show(
                            "Failed to encode the audio file. Check the Frosty log for details.",
                            "1OverAll Error", MessageBoxButton.OK);
                        return;
                    }

                    App.Logger?.Log($"[SoundImport] 1OverAll: encoded '{Path.GetFileName(inputPath)}' " +
                                    $"({chunkData.Length / 1024.0:F1} KB) — writing to {scopeDesc}...");

                    var errors = new List<Exception>();
                    int successCount = 0;

                    try
                    {
                        if (allSelected)
                        {
                            // ════════════════════════════════════════════════════════════════
                            // ALL VARIATIONS — direct chunk replace (no splicing).
                            // Write each unique chunk once, set SamplesOffset=0 on every
                            // variation's segment so viewer and game both start at byte 0.
                            // We deliberately bypass ImportIntoVariation here because its
                            // splice logic is wrong for a full replacement: it would read the
                            // already-replaced chunk and grow it on each subsequent call.
                            // ════════════════════════════════════════════════════════════════
                            var writtenChunkIndexes = new HashSet<int>();

                            for (int i = 0; i < maxVariations; i++)
                            {
                                try
                                {
                                    dynamic variation = soundWave.RuntimeVariations[i];
                                    int chunkIndex    = (int)variation.ChunkIndex;

                                    if (!writtenChunkIndexes.Contains(chunkIndex))
                                    {
                                        writtenChunkIndexes.Add(chunkIndex);
                                        dynamic soundDataChunk = soundWave.Chunks[chunkIndex];
                                        Guid chunkId = soundDataChunk.ChunkId;
                                        ChunkAssetEntry chunkEntry = App.AssetManager.GetChunkEntry(chunkId);
                                        if (chunkEntry == null)
                                            throw new Exception($"Chunk {chunkId} (ChunkIndex={chunkIndex}) not found.");
                                        App.AssetManager.ModifyChunk(chunkEntry.Id, (byte[])chunkData.Clone());
                                        soundDataChunk.ChunkSize = (uint)chunkData.Length;
                                        App.Logger?.Log($"[SoundImport] 1OverAll: wrote chunk #{chunkIndex} for variation #{i}");
                                    }

                                    soundWave.Seekable = false;
                                    int segIdx = (int)variation.FirstSegmentIndex;
                                    if (segIdx < (int)soundWave.Segments.Count)
                                    {
                                        soundWave.Segments[segIdx].SamplesOffset   = (uint)0;
                                        soundWave.Segments[segIdx].SeekTableOffset = 4294967295u;
                                    }
                                    variation.SegmentCount          = (byte)1;
                                    variation.FirstLoopSegmentIndex = (byte)0;
                                    variation.LastLoopSegmentIndex  = (byte)0;
                                    successCount++;
                                }
                                catch (Exception ex)
                                {
                                    errors.Add(new Exception($"Variation #{i}: {ex.Message}"));
                                    App.Logger?.LogError($"[SoundImport] 1OverAll all-path failed on variation #{i}: {ex.Message}");
                                }
                            }

                            int uniqueChunks = writtenChunkIndexes.Count;
                            App.Logger?.Log($"[SoundImport] 1OverAll: wrote {uniqueChunks} unique chunk(s), " +
                                            $"updated {successCount}/{maxVariations} variation(s). " +
                                            $"Expected mod size ≈ {uniqueChunks * chunkData.Length / 1024.0:F1} KB.");
                        }
                        else
                        {
                            // ════════════════════════════════════════════════════════════════
                            // SELECTED VARIATION(S) ONLY — use ImportIntoVariation which
                            // correctly handles the splice logic for shared chunks, preserving
                            // audio for the other (unselected) variations in the same chunk.
                            // ════════════════════════════════════════════════════════════════
                            foreach (int varIdx in selectedIndices)
                            {
                                try
                                {
                                    ImportIntoVariation(
                                        soundWave,
                                        varIdx,
                                        (byte[])chunkData.Clone(),
                                        (Action<string>)(msg => App.Logger?.Log($"[SoundImport] {msg}")));
                                    App.Logger?.Log($"[SoundImport] 1OverAll: imported into variation #{varIdx}");
                                    successCount++;
                                }
                                catch (Exception ex)
                                {
                                    errors.Add(new Exception($"Variation #{varIdx}: {ex.Message}"));
                                    App.Logger?.LogError($"[SoundImport] 1OverAll selected-path failed on variation #{varIdx}: {ex.Message}");
                                }
                            }
                        }

                        App.AssetManager.ModifyEbx(AssetEntry.Name, asset);
                        InvokeOnAssetModified();

                        if (errors.Count > 0)
                        {
                            string errorSummary = string.Join("\n", errors.Take(20).Select(e => "• " + e.Message));
                            if (errors.Count > 20) errorSummary += $"\n…and {errors.Count - 20} more (see log)";
                            FrostyMessageBox.Show(
                                $"Imported into {successCount}/{selectedIndices.Count} variation(s).\n\nErrors:\n{errorSummary}",
                                "1OverAll", MessageBoxButton.OK);
                        }
                        else
                        {
                            App.Logger?.Log($"[SoundImport] 1OverAll: ✓ Done — {successCount} variation(s) updated with '{Path.GetFileName(inputPath)}'.");
                        }
                    }
                    catch (Exception ex)
                    {
                        App.Logger?.LogError($"[SoundImport] 1OverAll fatal error: {ex.Message}");
                        FrostyMessageBox.Show("1OverAll failed:\n\n" + ex.Message, "1OverAll Error", MessageBoxButton.OK);
                    }
                })),

                // ── Button 4: export every SoundWaveAsset in the game to WAV ──
                new ToolbarItem("Export All", "Export every SoundWaveAsset in the game to WAV files", "", new RelayCommand((o) =>
                {
                    // ── Pick output root folder ──
                    var folderDlg = new OpenFileDialog
                    {
                        Title           = "Select output root folder for WAV export",
                        Filter          = "Folder|*.none_placeholder",
                        CheckFileExists = false,
                        CheckPathExists = true,
                        ValidateNames   = false,
                        FileName        = "Select this folder"
                    };
                    if (folderDlg.ShowDialog() != true) return;
                    string outputRoot = Path.GetDirectoryName(folderDlg.FileName);
                    if (string.IsNullOrEmpty(outputRoot) || !Directory.Exists(outputRoot)) return;

                    // ── Count assets first so progress bar is accurate ──
                    var allEntries = App.AssetManager
                        .EnumerateEbx("SoundWaveAsset")
                        .ToList();

                    if (allEntries.Count == 0)
                    {
                        FrostyMessageBox.Show(
                            "No SoundWaveAsset entries found in this project.",
                            "Export All", MessageBoxButton.OK);
                        return;
                    }

                    // ── Confirm — could be thousands of files ──
                    MessageBoxResult confirm = System.Windows.MessageBox.Show(
                        $"Found {allEntries.Count} SoundWaveAsset(s).\n\n" +
                        $"Output folder:\n  {outputRoot}\n\n" +
                        "Files will be organised by asset path.\n" +
                        "Variations with missing/localized chunks will be skipped.\n\n" +
                        "This may take several minutes. Continue?",
                        "Export All — Confirm",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information);
                    if (confirm != MessageBoxResult.Yes) return;

                    int totalExported  = 0;
                    int totalSkipped   = 0;
                    int totalAssets    = 0;
                    int errorCount     = 0;
                    var exportErrors   = new List<string>();

                    FrostyTaskWindow.Show("Export All SoundWaveAssets", "Starting...", (task) =>
                    {
                        int assetIdx = 0;
                        foreach (EbxAssetEntry entry in allEntries)
                        {
                            assetIdx++;
                            double progress = (assetIdx / (double)allEntries.Count) * 100.0;
                            task.Update($"[{assetIdx}/{allEntries.Count}] {entry.Name}", progress);

                            try
                            {
                                EbxAsset ebxAsset = App.AssetManager.GetEbx(entry);
                                if (ebxAsset == null) { totalSkipped++; continue; }

                                dynamic soundWave = ebxAsset.RootObject;
                                if (soundWave == null ||
                                    soundWave.RuntimeVariations == null ||
                                    (int)soundWave.RuntimeVariations.Count == 0)
                                {
                                    totalSkipped++;
                                    continue;
                                }

                                // asset path like "sound/weapons/blaster/fire"
                                // → output folder: outputRoot\sound\weapons\blaster\
                                // → filename base:  fire
                                string assetPath    = entry.Name.Replace('/', Path.DirectorySeparatorChar)
                                                                .Replace('\\', Path.DirectorySeparatorChar);
                                string assetDir     = Path.Combine(outputRoot, Path.GetDirectoryName(assetPath) ?? "");
                                string assetBaseName = Path.GetFileName(assetPath);

                                int varCount = (int)soundWave.RuntimeVariations.Count;
                                bool multiVariation = varCount > 1;

                                int varIdx = 0;
                                foreach (dynamic runtimeVariation in soundWave.RuntimeVariations)
                                {
                                    try
                                    {
                                        int channels, sampleRate;
                                        short[] samples = DecodeVariationToSamples(
                                            soundWave, runtimeVariation,
                                            out channels, out sampleRate);

                                        if (samples == null || samples.Length == 0)
                                        {
                                            totalSkipped++;
                                            varIdx++;
                                            continue;
                                        }

                                        // Single-variation assets: just assetName.wav
                                        // Multi-variation: assetName_var000.wav, assetName_var001.wav …
                                        string fileName = multiVariation
                                            ? $"{assetBaseName}_var{varIdx:D3}.wav"
                                            : $"{assetBaseName}.wav";

                                        string outputPath = Path.Combine(assetDir, fileName);
                                        WriteWavFile(outputPath, samples, channels, sampleRate);

                                        totalExported++;
                                    }
                                    catch (Exception ex)
                                    {
                                        errorCount++;
                                        string msg = $"{entry.Name} var#{varIdx}: {ex.Message}";
                                        exportErrors.Add(msg);
                                        App.Logger?.LogError($"[SoundExport] {msg}");
                                    }
                                    varIdx++;
                                }
                                totalAssets++;
                            }
                            catch (Exception ex)
                            {
                                errorCount++;
                                string msg = $"{entry.Name}: {ex.Message}";
                                exportErrors.Add(msg);
                                App.Logger?.LogError($"[SoundExport] {msg}");
                            }
                        }
                    });

                    // ── Summary ──
                    App.Logger?.Log($"[SoundExport] Done. {totalExported} WAV(s) written from {totalAssets} asset(s). " +
                                    $"Skipped: {totalSkipped}. Errors: {errorCount}.");

                    string summary = $"Export complete.\n\n" +
                                     $"  Assets processed : {totalAssets}\n" +
                                     $"  WAV files written: {totalExported}\n" +
                                     $"  Skipped (no chunk): {totalSkipped}\n" +
                                     $"  Errors           : {errorCount}\n\n" +
                                     $"Output root:\n  {outputRoot}";

                    if (exportErrors.Count > 0)
                    {
                        summary += "\n\nFirst errors (see log for full list):\n" +
                                   string.Join("\n", exportErrors.Take(10).Select(e => "• " + e));
                    }

                    FrostyMessageBox.Show(summary, "Export All — Complete", MessageBoxButton.OK);
                }))
            };
        }

        // ─────────────────────────────────────────────────────────────────────
        // EXPORT HELPERS
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Decodes one RuntimeVariation from a SoundWave to raw PCM samples.
        /// Returns null if the chunk is missing (localized / not loaded).
        /// </summary>
        private static short[] DecodeVariationToSamples(
            dynamic soundWave,
            dynamic runtimeVariation,
            out int outChannels,
            out int outSampleRate)
        {
            outChannels  = 1;
            outSampleRate = 24000;

            dynamic soundDataChunk = soundWave.Chunks[runtimeVariation.ChunkIndex];
            ChunkAssetEntry chunkEntry = App.AssetManager.GetChunkEntry(soundDataChunk.ChunkId);
            if (chunkEntry == null)
                return null;

            var decodedSamples = new List<short>();

            using (NativeReader reader = new NativeReader(App.AssetManager.GetChunk(chunkEntry)))
            {
                for (int i = 0; i < (int)runtimeVariation.SegmentCount; i++)
                {
                    var segment = soundWave.Segments[(int)runtimeVariation.FirstSegmentIndex + i];

                    // ── Bounds guard — must be before the header read ──────────────────
                    long samplesOffset = (long)(uint)segment.SamplesOffset;
                    if (samplesOffset + 12 > reader.Length)
                    {
                        App.Logger?.LogWarning(
                            $"[SoundExport] Segment SamplesOffset={samplesOffset} " +
                            $"beyond chunk length={reader.Length}. Skipping.");
                        continue;
                    }
                    // ──────────────────────────────────────────────────────────────────

                    reader.Position = samplesOffset;

                    // read header
                    reader.ReadUInt(Endian.Big);           // headerSize word
                    byte  codec    = reader.ReadByte();
                    int   channels = (reader.ReadByte() >> 2) + 1;
                    ushort sr      = reader.ReadUShort(Endian.Big);
                    uint   sc      = reader.ReadUInt(Endian.Big) & 0x00ffffff;

                    outChannels   = channels;
                    outSampleRate = sr;

                    reader.Position = samplesOffset;
                    long remaining = reader.Length - reader.Position;
                    long size = remaining;
                    int nextSegIdx = (int)runtimeVariation.FirstSegmentIndex + i + 1;
                    if (nextSegIdx < (int)soundWave.Segments.Count)
                    {
                        long nextOffset = (long)(uint)soundWave.Segments[nextSegIdx].SamplesOffset;
                        if (nextOffset > samplesOffset && nextOffset <= reader.Length)
                            size = nextOffset - reader.Position;
                    }
                    size = Math.Min(size, remaining);
                    if (size <= 0) continue;

                    byte[] soundBuf = reader.ReadBytes((int)size);

                    if (codec == 0x12)
                    {
                        decodedSamples.AddRange(Pcm16b.Decode(soundBuf));
                    }
                    else if (codec == 0x14)
                    {
                        decodedSamples.AddRange(XAS.Decode(soundBuf));
                    }
                    else if (codec == 0x15 || codec == 0x16)
                    {
                        EALayer3.Decode(soundBuf, soundBuf.Length,
                            (EALayer3.AudioCallback)((short[] data, int count, EALayer3.StreamInfo info) =>
                            {
                                if (info.streamIndex != -1)
                                    decodedSamples.AddRange(data);
                            }));
                    }
                    // unsupported codec — skip segment silently
                }
            }

            return decodedSamples.Count > 0 ? decodedSamples.ToArray() : null;
        }

        /// <summary>
        /// Writes a 16-bit PCM WAV file using NAudio.
        /// </summary>
        private static void WriteWavFile(string outputPath, short[] samples, int channels, int sampleRate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
            var waveFormat = new WaveFormat(sampleRate, 16, channels);
            using (var writer = new WaveFileWriter(outputPath, waveFormat))
            {
                // Convert short[] → byte[] (little-endian 16-bit PCM) for NAudio's Write()
                byte[] bytes = new byte[samples.Length * 2];
                Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
                writer.Write(bytes, 0, bytes.Length);
            }
        }

        /// <summary>
        /// Natural sort key so Track_2 comes before Track_10.
        /// Splits the filename into text and numeric chunks and pads numeric parts.
        /// </summary>
        private static string NaturalSortKey(string name)
        {
            var parts = System.Text.RegularExpressions.Regex.Split(name, @"(\d+)");
            return string.Concat(parts.Select(p =>
                int.TryParse(p, out int n) ? n.ToString("D10") : p.ToLowerInvariant()));
        }

        protected override List<SoundDataTrack> InitialLoad(FrostyTaskWindow task)
        {
            List<SoundDataTrack> retVal = new List<SoundDataTrack>();
            dynamic soundWave = RootObject;

            int index = 0;
            int totalCount = soundWave.RuntimeVariations.Count;

            foreach (dynamic runtimeVariation in soundWave.RuntimeVariations)
            {
                task.Update(status: "Loading Track #" + (index + 1), progress: ((index + 1) / (double)totalCount) * 100.0d);

                SoundDataTrack track = new SoundDataTrack {Name = "Track #" + ((index++) + 1)};

                dynamic soundDataChunk = soundWave.Chunks[runtimeVariation.ChunkIndex];
                ChunkAssetEntry chunkEntry = App.AssetManager.GetChunkEntry(soundDataChunk.ChunkId);

                if (chunkEntry == null)
                {
                    App.Logger.LogWarning($"SoundChunk {soundDataChunk.ChunkId} doesn't exist. This could be because its a LocalizedChunk that is not loaded by your game.");
                }
                else
                {
                    using (NativeReader reader = new NativeReader(App.AssetManager.GetChunk(chunkEntry)))
                    {
                        List<short> decodedSoundBuf = new List<short>();
                        double startLoopingTime = 0.0;
                        double loopingDuration = 0.0;

                        for (int i = 0; i < runtimeVariation.SegmentCount; i++)
                        {
                            var segment = soundWave.Segments[runtimeVariation.FirstSegmentIndex + i];

                            // ── Bounds guard ──────────────────────────────────────────────────
                            // After a chunk has been replaced by Import/1OverAll, stale
                            // SamplesOffset values in the EBX metadata may point past the end
                            // of the new (smaller) chunk. Reading the header from a bad offset
                            // produces garbage codec/size values which cause Pcm16b.Decode to
                            // try to allocate billions of entries → "Array dimensions exceeded".
                            // Validate BEFORE touching the reader so we skip completely.
                            long samplesOffset = (long)(uint)segment.SamplesOffset;
                            if (samplesOffset + 12 > reader.Length)
                            {
                                App.Logger?.LogWarning(
                                    $"[SoundEditor] Segment {(int)runtimeVariation.FirstSegmentIndex + i} " +
                                    $"SamplesOffset={samplesOffset} is beyond chunk length={reader.Length}. " +
                                    "Skipping (chunk was likely replaced by Import/1OverAll).");
                                continue;
                            }
                            // ──────────────────────────────────────────────────────────────────

                            reader.Position = samplesOffset;

                            uint headerSize = reader.ReadUInt(Endian.Big) & 0x00ffffff;
                            byte codec = reader.ReadByte();
                            int channels = (reader.ReadByte() >> 2) + 1;
                            ushort sampleRate = reader.ReadUShort(Endian.Big);
                            uint sampleCount = reader.ReadUInt(Endian.Big) & 0x00ffffff;

                            switch (codec)
                            {
                                case 0x12: track.Codec = "Pcm16Big"; break;
                                case 0x14: track.Codec = "Xas1"; break;
                                case 0x15: track.Codec = "EaLayer31"; break;
                                case 0x16: track.Codec = "EaLayer32Pcm"; break;
                                default: track.Codec = "Unknown (" + codec.ToString("x2") + ")"; break;
                            }

                            reader.Position = samplesOffset;

                            long remaining = reader.Length - reader.Position;
                            long size = remaining;

                            int nextSegIdx2 = (int)runtimeVariation.FirstSegmentIndex + i + 1;
                            if (nextSegIdx2 < (int)soundWave.Segments.Count)
                            {
                                long nextOffset = (long)(uint)soundWave.Segments[nextSegIdx2].SamplesOffset;
                                if (nextOffset > samplesOffset && nextOffset <= reader.Length)
                                    size = nextOffset - reader.Position;
                            }

                            size = Math.Min(size, remaining);
                            if (size <= 0) continue;

                            byte[] soundBuf = reader.ReadBytes((int)size);
                            double duration = 0.0;

                            if (codec == 0x12)
                            {
                                short[] data = Pcm16b.Decode(soundBuf);
                                decodedSoundBuf.AddRange(data);
                                duration += (data.Length / channels) / (double)sampleRate;
                                sampleCount = (uint)data.Length;
                            }
                            else if (codec == 0x14)
                            {
                                short[] data = XAS.Decode(soundBuf);
                                decodedSoundBuf.AddRange(data);
                                duration += (data.Length / channels) / (double)sampleRate;
                                sampleCount = (uint)data.Length;
                            }
                            else if (codec == 0x15 || codec == 0x16)
                            {
                                sampleCount = 0;
                                EALayer3.Decode(soundBuf, soundBuf.Length, (EALayer3.AudioCallback)((short[] data, int count, EALayer3.StreamInfo info) =>
                                {
                                    if (info.streamIndex == -1)
                                        return;
                                    sampleCount += (uint)data.Length;
                                    decodedSoundBuf.AddRange(data);
                                }));
                                duration += (sampleCount / channels) / (double)sampleRate;
                            }

                            if (runtimeVariation.SegmentCount > 1)
                            {
                                if (i < runtimeVariation.FirstLoopSegmentIndex)
                                {
                                    startLoopingTime += duration;
                                    track.LoopStart += sampleCount;
                                }
                                if (i >= runtimeVariation.FirstLoopSegmentIndex && i <= runtimeVariation.LastLoopSegmentIndex)
                                {
                                    loopingDuration += duration;
                                    track.LoopEnd += sampleCount;
                                }
                            }

                            track.SampleRate = sampleRate;
                            track.ChannelCount = channels;
                            track.Duration += duration;
                        }

                        track.LoopEnd += track.LoopStart;
                        track.Samples = decodedSoundBuf.ToArray();

                        var maxPeakProvider = new MaxPeakProvider();
                        var rmsPeakProvider = new RmsPeakProvider(200); // e.g. 200
                        var samplingPeakProvider = new SamplingPeakProvider(200); // e.g. 200
                        var averagePeakProvider = new AveragePeakProvider(4); // e.g. 4

                        var topSpacerColor = System.Drawing.Color.FromArgb(64, 83, 22, 3);
                        var soundCloudOrangeTransparentBlocks = new SoundCloudBlockWaveFormSettings(System.Drawing.Color.FromArgb(196, 197, 53, 0), topSpacerColor, System.Drawing.Color.FromArgb(196, 79, 26, 0),
                                                                                                    System.Drawing.Color.FromArgb(64, 79, 79, 79))
                        {
                            Name = "SoundCloud Orange Transparent Blocks",
                            PixelsPerPeak = 2,
                            SpacerPixels = 1,
                            TopSpacerGradientStartColor = topSpacerColor,
                            BackgroundColor = System.Drawing.Color.Transparent,
                            Width = 800,
                            TopHeight = 50,
                            BottomHeight = 30,
                        };

                        try
                        {
                            var renderer = new WaveFormRenderer();
                            var image = renderer.Render(track.Samples, maxPeakProvider, soundCloudOrangeTransparentBlocks);

                            using (var ms = new MemoryStream())
                            {
                                image.Save(ms, ImageFormat.Png);
                                ms.Seek(0, SeekOrigin.Begin);

                                var bitmapImage = new BitmapImage();
                                bitmapImage.BeginInit();
                                bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                                bitmapImage.StreamSource = ms;
                                bitmapImage.EndInit();

                                var target = new RenderTargetBitmap(bitmapImage.PixelWidth, bitmapImage.PixelHeight, bitmapImage.DpiX, bitmapImage.DpiY, PixelFormats.Pbgra32);
                                var visual = new DrawingVisual();

                                using (var r = visual.RenderOpen())
                                {
                                    visual.SetValue(RenderOptions.EdgeModeProperty, EdgeMode.Aliased);
                                    r.DrawImage(bitmapImage, new Rect(0, 0, bitmapImage.Width, bitmapImage.Height));

                                    if (loopingDuration > 0)
                                    {
                                        r.DrawLine(new Pen(Brushes.White, 1.0),
                                            new Point((int)((startLoopingTime / track.Duration) * soundCloudOrangeTransparentBlocks.Width), soundCloudOrangeTransparentBlocks.TopHeight),
                                            new Point((int)((startLoopingTime / track.Duration) * soundCloudOrangeTransparentBlocks.Width), (int)bitmapImage.Height));
                                        r.DrawLine(new Pen(Brushes.White, 1.0),
                                            new Point((int)(((startLoopingTime + loopingDuration) / track.Duration) * soundCloudOrangeTransparentBlocks.Width), soundCloudOrangeTransparentBlocks.TopHeight),
                                            new Point((int)(((startLoopingTime + loopingDuration) / track.Duration) * soundCloudOrangeTransparentBlocks.Width), (int)bitmapImage.Height));
                                        r.DrawLine(new Pen(Brushes.White, 1.0),
                                            new Point((int)((startLoopingTime / track.Duration) * soundCloudOrangeTransparentBlocks.Width), (int)bitmapImage.Height),
                                            new Point((int)(((startLoopingTime + loopingDuration) / track.Duration) * soundCloudOrangeTransparentBlocks.Width), (int)bitmapImage.Height));
                                    }
                                }

                                target.Render(visual);
                                target.Freeze();
                                track.WaveForm = target;
                            }
                        }
                        catch (Exception)
                        {
                        }

                        track.SegmentCount = runtimeVariation.SegmentCount;
                    }
                }

                retVal.Add(track);
            }

            foreach (dynamic localization in soundWave.Localization)
            {
                for (int i = 0; i < localization.VariationCount; i++)
                {
                    SoundDataTrack track = retVal[i + localization.FirstVariationIndex];

                    PointerRef pr = localization.Language;
                    EbxAsset asset = App.AssetManager.GetEbx(App.AssetManager.GetEbxEntry(pr.External.FileGuid));
                    dynamic obj = asset.GetObject(pr.External.ClassGuid);

                    track.Language = obj.__Id;
                }
            }

            return retVal;
        }
    }

    public class FrostyNewWaveEditor : FrostySoundDataEditor
    {
        public FrostyNewWaveEditor()
            : base(null)
        {
        }

        public FrostyNewWaveEditor(ILogger inLogger)
            : base(inLogger)
        {
        }

        protected override List<SoundDataTrack> InitialLoad(FrostyTaskWindow task)
        {
            List<SoundDataTrack> retVal = new List<SoundDataTrack>();
            dynamic newWave = RootObject;

            int index = 0;
            foreach (dynamic soundDataChunk in newWave.Chunks)
            {
                SoundDataTrack track = new SoundDataTrack {Name = "Track #" + ((index++) + 1)};

                ChunkAssetEntry chunkEntry = App.AssetManager.GetChunkEntry(soundDataChunk.ChunkId);

                if (chunkEntry == null)
                {
                    App.Logger.LogWarning($"SoundChunk {soundDataChunk.ChunkId} doesn't exist. This could be because its a LocalizedChunk that is not loaded by your game.");
                }
                else
                {
                    using (NativeReader reader = new NativeReader(App.AssetManager.GetChunk(chunkEntry)))
                    {
                        List<short> decodedSoundBuf = new List<short>();
                        reader.Position = 0;

                        uint headerSize = reader.ReadUInt(Endian.Big) & 0x00ffffff;
                        byte codec = reader.ReadByte();
                        int channels = (reader.ReadByte() >> 2) + 1;
                        ushort sampleRate = reader.ReadUShort(Endian.Big);
                        uint sampleCount = reader.ReadUInt(Endian.Big) & 0x00ffffff;

                        switch (codec)
                        {
                            case 0x12: track.Codec = "Pcm16Big"; break;
                            case 0x14: track.Codec = "Xas1"; break;
                            case 0x15: track.Codec = "EaLayer31"; break;
                            case 0x16: track.Codec = "EaLayer32Pcm"; break;
                            case 0x1c: track.Codec = "EaOpus"; break;
                            default: track.Codec = "Unknown (" + codec.ToString("x2") + ")"; break;
                        }

                        reader.Position = 0;
                        byte[] soundBuf = reader.ReadToEnd();
                        double duration = 0.0;

                        if (codec == 0x12)
                        {
                            short[] data = Pcm16b.Decode(soundBuf);
                            decodedSoundBuf.AddRange(data);
                            duration += (data.Length / channels) / (double)sampleRate;
                        }
                        else if (codec == 0x14)
                        {
                            short[] data = XAS.Decode(soundBuf);
                            decodedSoundBuf.AddRange(data);
                            duration += (data.Length / channels) / (double)sampleRate;
                        }
                        else if (codec == 0x15 || codec == 0x16 || codec == 0x1c)
                        {
                            sampleCount = 0;
                            EALayer3.Decode(soundBuf, soundBuf.Length, (EALayer3.AudioCallback)((short[] data, int count, EALayer3.StreamInfo info) =>
                            {
                                if (info.streamIndex == -1)
                                    return;
                                sampleCount += (uint)data.Length;
                                decodedSoundBuf.AddRange(data);
                            }));
                            duration += (sampleCount / channels) / (double)sampleRate;
                        }

                        track.SampleRate = sampleRate;
                        track.ChannelCount = channels;
                        track.Duration += duration;
                        track.Samples = decodedSoundBuf.ToArray();

                        var maxPeakProvider = new MaxPeakProvider();
                        var rmsPeakProvider = new RmsPeakProvider(200); // e.g. 200
                        var samplingPeakProvider = new SamplingPeakProvider(200); // e.g. 200
                        var averagePeakProvider = new AveragePeakProvider(4); // e.g. 4

                        var topSpacerColor = System.Drawing.Color.FromArgb(64, 83, 22, 3);
                        var soundCloudOrangeTransparentBlocks = new SoundCloudBlockWaveFormSettings(System.Drawing.Color.FromArgb(196, 197, 53, 0), topSpacerColor, System.Drawing.Color.FromArgb(196, 79, 26, 0),
                                                                                                    System.Drawing.Color.FromArgb(64, 79, 79, 79))
                        {
                            Name = "SoundCloud Orange Transparent Blocks",
                            PixelsPerPeak = 2,
                            SpacerPixels = 1,
                            TopSpacerGradientStartColor = topSpacerColor,
                            BackgroundColor = System.Drawing.Color.Transparent,
                            Width = 800,
                            TopHeight = 50,
                            BottomHeight = 30,
                        };

                        try
                        {
                            var renderer = new WaveFormRenderer();
                            var image = renderer.Render(decodedSoundBuf.ToArray(), maxPeakProvider, soundCloudOrangeTransparentBlocks);

                            using (var ms = new MemoryStream())
                            {
                                image.Save(ms, ImageFormat.Png);
                                ms.Seek(0, SeekOrigin.Begin);

                                var bitmapImage = new BitmapImage();
                                bitmapImage.BeginInit();
                                bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                                bitmapImage.StreamSource = ms;
                                bitmapImage.EndInit();

                                var target = new RenderTargetBitmap(bitmapImage.PixelWidth, bitmapImage.PixelHeight, bitmapImage.DpiX, bitmapImage.DpiY, PixelFormats.Pbgra32);
                                var visual = new DrawingVisual();

                                using (var r = visual.RenderOpen())
                                {
                                    r.DrawImage(bitmapImage, new Rect(0, 0, bitmapImage.Width, bitmapImage.Height));
                                }

                                target.Render(visual);
                                target.Freeze();
                                track.WaveForm = target;
                            }
                        }
                        catch (Exception)
                        {
                        }

                        track.SegmentCount = 1;
                    }
                }

                retVal.Add(track);
            }

            return retVal;
        }
    }

    public class FrostyHarmonySampleBankEditor : FrostySoundDataEditor
    {
        public FrostyHarmonySampleBankEditor()
            : base(null)
        {
        }

        public FrostyHarmonySampleBankEditor(ILogger inLogger)
            : base(inLogger)
        {
        }

        protected override List<SoundDataTrack> InitialLoad(FrostyTaskWindow task)
        {
            List<SoundDataTrack> retVal = new List<SoundDataTrack>();

            dynamic soundWave = RootObject;
            dynamic ramChunk = soundWave.Chunks[soundWave.RamChunkIndex];
            

            int index = 0;

            ChunkAssetEntry ramChunkEntry = App.AssetManager.GetChunkEntry(ramChunk.ChunkId);
            

            NativeReader streamChunkReader = null;
            if (soundWave.StreamChunkIndex != 255)
            {
                dynamic streamChunk = soundWave.Chunks[soundWave.StreamChunkIndex];
                ChunkAssetEntry streamChunkEntry = App.AssetManager.GetChunkEntry(streamChunk.ChunkId);
                streamChunkReader = new NativeReader(App.AssetManager.GetChunk(streamChunkEntry));
            }

            using (NativeReader reader = new NativeReader(App.AssetManager.GetChunk(ramChunkEntry)))
            {
                reader.Position = 0x0a;
                int datasetCount = reader.ReadUShort();

                reader.Position = 0x20;
                int dataOffset = reader.ReadInt();

                reader.Position = 0x50;
                List<int> offsets = new List<int>();
                for (int i = 0; i < datasetCount; i++)
                {
                    offsets.Add(reader.ReadInt());
                    reader.Position += 4;
                }

                foreach (int offset in offsets)
                {
                    reader.Position = offset + 0x3c;
                    int blockCount = reader.ReadUShort();
                    reader.Position += 0x0a;

                    int fileOffset = -1;
                    bool streaming = false;

                    for (int i = 0; i < blockCount; i++)
                    {
                        uint blockType = reader.ReadUInt();
                        if (blockType == 0x2e4f4646)
                        {
                            reader.Position += 4;
                            fileOffset = reader.ReadInt();
                            reader.Position += 0x0c;

                            streaming = true;
                        }
                        else if (blockType == 0x2e52414d)
                        {
                            reader.Position += 4;
                            fileOffset = reader.ReadInt() + dataOffset;
                            reader.Position += 0x0c;
                        }
                        else
                        {
                            reader.Position += 0x14;
                        }
                    }

                    if (fileOffset != -1)
                    {
                        NativeReader actualReader = reader;
                        if (streaming)
                            actualReader = streamChunkReader;

                        SoundDataTrack track = new SoundDataTrack {Name = "Track #" + (index++)};

                        actualReader.Position = fileOffset;
                        List<short> decodedSoundBuf = new List<short>();

                        uint headerSize = actualReader.ReadUInt(Endian.Big) & 0x00ffffff;
                        byte codec = actualReader.ReadByte();
                        int channels = (actualReader.ReadByte() >> 2) + 1;
                        ushort sampleRate = actualReader.ReadUShort(Endian.Big);
                        uint sampleCount = actualReader.ReadUInt(Endian.Big) & 0x00ffffff;

                        switch (codec)
                        {
                            case 0x14: track.Codec = "XAS"; break;
                            case 0x15: track.Codec = "EALayer3 v5"; break;
                            case 0x16: track.Codec = "EALayer3 v6"; break;
                            default: track.Codec = "Unknown (" + codec.ToString("x2") + ")"; break;
                        }

                        actualReader.Position = fileOffset;
                        byte[] soundBuf = actualReader.ReadToEnd();
                        double duration = 0.0;

                        if (codec == 0x14)
                        {
                            short[] data = XAS.Decode(soundBuf);
                            decodedSoundBuf.AddRange(data);
                            duration += (data.Length / channels) / (double)sampleRate;
                        }
                        else if (codec == 0x15 || codec == 0x16)
                        {
                            sampleCount = 0;
                            EALayer3.Decode(soundBuf, soundBuf.Length, (EALayer3.AudioCallback)((short[] data, int count, EALayer3.StreamInfo info) =>
                            {
                                if (info.streamIndex == -1)
                                    return;
                                sampleCount += (uint)data.Length;
                                decodedSoundBuf.AddRange(data);
                            }));
                            duration += (sampleCount / channels) / (double)sampleRate;
                        }

                        track.Duration += duration;
                        track.Samples = decodedSoundBuf.ToArray();

                        var maxPeakProvider = new MaxPeakProvider();
                        var rmsPeakProvider = new RmsPeakProvider(200); // e.g. 200
                        var samplingPeakProvider = new SamplingPeakProvider(200); // e.g. 200
                        var averagePeakProvider = new AveragePeakProvider(4); // e.g. 4

                        var topSpacerColor = System.Drawing.Color.FromArgb(64, 83, 22, 3);
                        var soundCloudOrangeTransparentBlocks = new SoundCloudBlockWaveFormSettings(System.Drawing.Color.FromArgb(196, 197, 53, 0), topSpacerColor, System.Drawing.Color.FromArgb(196, 79, 26, 0),
                                                                                                    System.Drawing.Color.FromArgb(64, 79, 79, 79))
                        {
                            Name = "SoundCloud Orange Transparent Blocks",
                            PixelsPerPeak = 2,
                            SpacerPixels = 1,
                            TopSpacerGradientStartColor = topSpacerColor,
                            BackgroundColor = System.Drawing.Color.Transparent,
                            Width = 800,
                            TopHeight = 50,
                            BottomHeight = 30,
                        };

                        try
                        {
                            var renderer = new WaveFormRenderer();
                            var image = renderer.Render(decodedSoundBuf.ToArray(), maxPeakProvider, soundCloudOrangeTransparentBlocks);

                            using (var ms = new MemoryStream())
                            {
                                image.Save(ms, ImageFormat.Png);
                                ms.Seek(0, SeekOrigin.Begin);

                                var bitmapImage = new BitmapImage();
                                bitmapImage.BeginInit();
                                bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                                bitmapImage.StreamSource = ms;
                                bitmapImage.EndInit();

                                var target = new RenderTargetBitmap(bitmapImage.PixelWidth, bitmapImage.PixelHeight, bitmapImage.DpiX, bitmapImage.DpiY, PixelFormats.Pbgra32);
                                var visual = new DrawingVisual();

                                using (var r = visual.RenderOpen())
                                {
                                    r.DrawImage(bitmapImage, new Rect(0, 0, bitmapImage.Width, bitmapImage.Height));
                                }

                                target.Render(visual);
                                track.WaveForm = target;
                            }
                        }
                        catch (Exception)
                        {
                        }

                        track.SegmentCount = 1;
                        retVal.Add(track);
                    }
                }
            }

            return retVal;
        }
    }

    public class FrostyOctaneSoundEditor : FrostySoundDataEditor
    {
        public FrostyOctaneSoundEditor()
            : base(null)
        {
        }

        public FrostyOctaneSoundEditor(ILogger inLogger)
            : base(inLogger)
        {
        }
    }

    public class FrostyImpulseResponseEditor : FrostySoundDataEditor
    {
        public FrostyImpulseResponseEditor()
            : base(null)
        {
        }

        public FrostyImpulseResponseEditor(ILogger inLogger)
            : base(inLogger)
        {
        }
    }
}
