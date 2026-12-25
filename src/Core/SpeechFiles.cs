using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;

namespace Glide.Core
{
    /// <summary>One file on the internet, and what Glide needs from it.</summary>
    public sealed class SpeechDownload
    {
        public string What, Address, Sha256;
        public long Bytes;
        /// <summary>The files to take out of the archive. Null if the download is the file itself.</summary>
        public string[] Members;
    }

    /// <summary>
    /// The files behind the speech recognition: the engine sherpa-onnx, NVIDIA's model and the speech detector.
    /// They live in Glide's own data folder. Nothing is installed into Windows.
    /// </summary>
    public static class SpeechFiles
    {
        public const string Size = "about 0.5 GB to download, 0.7 GB on the disk";
        private const string Source = "https://github.com/k2-fsa/sherpa-onnx/releases/download/";
        private const string Engine = "sherpa-onnx-v2.0.4-win-x64-shared-MT-Release", Model = "sherpa-onnx-nemo-parakeet-unified-en-0.6b-int8-non-streaming";

        public static readonly SpeechDownload[] Downloads =
        {
            new SpeechDownload
            {
                What = "the speech engine", Address = Source + "v2.0.4/" + Engine + ".tar.bz2", Bytes = 33731595, Sha256 = "111D4A471E049B65137BEF589837F4FDCAB4D4732CC4E4A7F2412F16063D41BC",
                Members = new[] { Engine + "/lib/onnxruntime.dll", Engine + "/lib/sherpa-onnx-c-api.dll" }
            },
            new SpeechDownload { What = "the speech detector", Address = Source + "asr-models/silero_vad.onnx", Bytes = 643854, Sha256 = "9E2449E1087496D8D4CABA907F23E0BD3F78D91FA552479BB9C23AC09CBB1FD6" },
            new SpeechDownload
            {
                What = "the speech model", Address = Source + "asr-models/" + Model + ".tar.bz2", Bytes = 501350460, Sha256 = "99F63605B3A85A54C250C0869670A687B7D6598A47BF2421515E1F839A76E150",
                Members = new[] { Model + "/encoder.int8.onnx", Model + "/decoder.int8.onnx", Model + "/joiner.int8.onnx", Model + "/tokens.txt" }
            }
        };

        private static readonly Dictionary<string, long> Sizes = new Dictionary<string, long>
        {
            { "onnxruntime.dll", 17799168 }, { "sherpa-onnx-c-api.dll", 5864960 }, { "silero_vad.onnx", 643854 },
            { "encoder.int8.onnx", 654040552 }, { "decoder.int8.onnx", 7257753 }, { "joiner.int8.onnx", 1735860 }, { "tokens.txt", 8952 }
        };

        /// <summary>True if every file is there in its full size.</summary>
        public static bool AreIn(string folder)
        {
            return Sizes.All(f => { var i = new FileInfo(Path.Combine(folder, f.Key)); return i.Exists && i.Length == f.Value; });
        }

        /// <summary>
        /// Fetches the files. Each download must be, bit for bit, the one that Glide was built and tested with.
        /// Whatever goes wrong, nothing half-finished is left behind. Throws a <see cref="SpeechException"/>.
        /// </summary>
        /// <param name="progress">What is being done, and how far it has got from 0 to 1.</param>
        public static void Install(string folder, Action<string, double> progress, CancellationToken stop) { Install(folder, Downloads, Fetch, progress, stop); }

        /// <summary>For tests, which bring their own downloads.</summary>
        public static void Install(string folder, IList<SpeechDownload> downloads, Func<string, Stream> open, Action<string, double> progress, CancellationToken stop)
        {
            string work = folder + ".new", ready = Path.Combine(work, "ready");
            try
            {
                if (Directory.Exists(work)) Directory.Delete(work, true);
                Directory.CreateDirectory(ready);
                double all = downloads.Sum(d => (double)d.Bytes), before = 0;
                foreach (SpeechDownload d in downloads)
                {
                    string file = Path.Combine(work, "download");
                    double start = before;
                    Save(d, open, file, n => progress("Downloading " + d.What, (start + n) / all), stop);
                    before += d.Bytes;
                    if (d.Members == null) File.Move(file, Path.Combine(ready, d.Address.Substring(d.Address.LastIndexOf('/') + 1)));
                    else
                    {
                        progress("Unpacking " + d.What, before / all);
                        Unpack(d, file, Path.Combine(work, "unpacked"), ready, stop);
                    }
                }
                stop.ThrowIfCancellationRequested();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                Directory.Move(ready, folder);
            }
            catch (WebException e) { throw new SpeechException("The download failed: " + e.Message); }
            catch (IOException e) { throw new SpeechException("The files could not be saved: " + e.Message); }
            catch (UnauthorizedAccessException e) { throw new SpeechException("The files could not be saved: " + e.Message); }
            finally
            {
                try { if (Directory.Exists(work)) Directory.Delete(work, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static Stream Fetch(string address)
        {
            var request = (HttpWebRequest)WebRequest.Create(address);
            request.UserAgent = "Glide";
            request.ReadWriteTimeout = 30000;
            return request.GetResponse().GetResponseStream();
        }

        private static void Save(SpeechDownload d, Func<string, Stream> open, string file, Action<long> progress, CancellationToken stop)
        {
            using (var sha = SHA256.Create())
            {
                using (Stream from = open(d.Address))
                using (var to = new CryptoStream(File.Create(file), sha, CryptoStreamMode.Write))
                {
                    var part = new byte[1 << 18];
                    long sum = 0;
                    for (int n; (n = from.Read(part, 0, part.Length)) > 0; )
                    {
                        stop.ThrowIfCancellationRequested();
                        to.Write(part, 0, n);
                        progress(sum += n);
                    }
                }
                if (BitConverter.ToString(sha.Hash).Replace("-", "") != d.Sha256)
                    throw new SpeechException("What arrived for " + d.What + " is not the expected file, so it was thrown away. Try again later.");
            }
        }

        /// <summary>Takes only the named files out of the archive, with the tar program that comes with Windows.</summary>
        private static void Unpack(SpeechDownload d, string archive, string work, string to, CancellationToken stop)
        {
            Directory.CreateDirectory(work);
            string tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
            if (!File.Exists(tar)) throw new SpeechException("This Windows has no tar.exe, which is needed to unpack the files.");
            var start = new ProcessStartInfo(tar, "-xf \"" + archive + "\" -C \"" + work + "\" " + string.Join(" ", d.Members.Select(m => "\"" + m + "\""))) { UseShellExecute = false, CreateNoWindow = true };
            using (Process p = Process.Start(start))
            {
                while (!p.WaitForExit(200))
                    if (stop.IsCancellationRequested) { p.Kill(); p.WaitForExit(); }
                stop.ThrowIfCancellationRequested();
                if (p.ExitCode != 0) throw new SpeechException("The files for " + d.What + " could not be unpacked.");
            }
            foreach (string m in d.Members) File.Move(Path.Combine(work, m.Replace('/', '\\')), Path.Combine(to, m.Substring(m.LastIndexOf('/') + 1)));
            Directory.Delete(work, true);
            File.Delete(archive);
        }
    }
}
