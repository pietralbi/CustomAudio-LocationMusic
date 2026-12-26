using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace CustomAudio
{
    internal sealed class AudioLoader : IDisposable
    {
        private const int Limit = 4;
        private sealed class Job
        {
            internal string Path = "";
            internal bool Stream;
            internal bool Priority;
            internal UnityWebRequest? Request;
            internal Action<AudioClip?>? Completed;
        }

        private readonly Dictionary<string, Job> jobs = new Dictionary<string, Job>(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<Job> pending = new LinkedList<Job>();
        private readonly List<Job> active = new List<Job>(Limit);
        private readonly Action<string> log;
        private readonly Action<string> warn;
        private int started, failures, peak;
        private ulong bytes;
        private bool disposed;

        internal AudioLoader(Action<string> log, Action<string> warn)
        {
            this.log = log;
            this.warn = warn;
        }

        internal string Stats => $"requests={started}, bytes={bytes}, failed={failures}, pending={pending.Count}, active={active.Count}, peak={peak}";

        internal void Schedule(string path, bool stream, Action<AudioClip?> completed)
        {
            if (!jobs.TryGetValue(path, out var job))
            {
                job = new Job { Path = path, Stream = stream };
                jobs.Add(path, job);
                pending.AddLast(job);
            }
            job.Completed += completed;
        }

        internal void Prioritize(IEnumerable<string> paths)
        {
            foreach (string path in paths.Reverse())
            {
                if (jobs.TryGetValue(path, out var job) && !job.Priority && pending.Remove(job))
                {
                    job.Priority = true;
                    pending.AddFirst(job);
                }
            }
        }

        internal IEnumerator Run()
        {
            while (!disposed && (pending.Count > 0 || active.Count > 0))
            {
                for (int i = active.Count - 1; i >= 0; i--)
                {
                    var job = active[i];
                    if (!job.Request!.isDone)
                        continue;
                    active.RemoveAt(i);
                    Finish(job);
                }

                while (active.Count < Limit && pending.First != null)
                {
                    Job job = pending.First.Value;
                    pending.RemoveFirst();
                    try
                    {
                        var request = UnityWebRequestMultimedia.GetAudioClip(new Uri(job.Path).AbsoluteUri, AudioType.UNKNOWN);
                        job.Request = request;
                        ((DownloadHandlerAudioClip)request.downloadHandler).streamAudio = job.Stream;
                        request.SendWebRequest();
                        started++;
                        active.Add(job);
                        peak = Math.Max(peak, active.Count);
                    }
                    catch (Exception ex)
                    {
                        job.Request?.Dispose();
                        Fail(job, ex.Message);
                        Notify(job, null);
                    }
                }
                yield return null;
            }
            if (!disposed)
                log($"Audio queue complete: {Stats}");
        }

        private void Finish(Job job)
        {
            AudioClip? clip = null;
            using (var request = job.Request!)
            {
                try
                {
                    bytes += request.downloadedBytes;
                    if (request.result != UnityWebRequest.Result.Success)
                        Fail(job, request.error);
                    else
                    {
                        clip = DownloadHandlerAudioClip.GetContent(request);
                        if (clip == null)
                            Fail(job, "Empty audio clip");
                        else
                            clip.name = System.IO.Path.GetFileNameWithoutExtension(job.Path);
                    }
                }
                catch (Exception ex)
                {
                    Fail(job, ex.Message);
                    clip = null;
                }
            }
            job.Request = null;
            Notify(job, clip);
        }

        private void Notify(Job job, AudioClip? clip)
        {
            var completed = job.Completed;
            job.Completed = null;
            if (completed == null)
                return;
            foreach (Action<AudioClip?> callback in completed.GetInvocationList())
            {
                try
                {
                    callback(clip);
                }
                catch (Exception ex)
                {
                    warn($"Cannot apply {job.Path}: {ex}");
                }
            }
        }

        private void Fail(Job job, string message)
        {
            failures++;
            warn($"Cannot load {job.Path}: {message}");
        }

        public void Dispose()
        {
            disposed = true;
            foreach (var job in active)
            {
                using (var request = job.Request!)
                    request.Abort();
            }
            active.Clear();
            pending.Clear();
            jobs.Clear();
        }
    }
}
