using BepInEx;
using BepInEx.Configuration;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace CustomAudio
{
    public partial class BepInExPlugin
    {
        private ConfigEntry<bool> asyncLoading = null!;
        private AudioLoader? loader;
        private readonly AudioCatalog music = new AudioCatalog(message => CustomAudioLogger.LogWarning(message));
        private readonly Dictionary<Dictionary<string, AudioClip>, AudioClip[]> arrays = new Dictionary<Dictionary<string, AudioClip>, AudioClip[]>();
        private readonly List<WeakReference<Component>> effects = new List<WeakReference<Component>>();
        private readonly List<WeakReference<AudioMan>> ambients = new List<WeakReference<AudioMan>>();
        private readonly List<WeakReference<EnvMan>> environments = new List<WeakReference<EnvMan>>();
        private readonly List<(WeakReference<MusicLocation> location, WeakReference<AudioSource> source, AudioClip original)> locations =
            new List<(WeakReference<MusicLocation>, WeakReference<AudioSource>, AudioClip)>();
        private readonly HashSet<AudioClip> loadedMusic = new HashSet<AudioClip>();
        private bool effectsPending, ambientPending, musicPending, firstPlayback;
        private float startTime, worstFrame;
        private int stalls;
        private int musicRevision;
        private bool refreshingEnvironments;

        private static AudioClip[] CachedClips(Dictionary<string, AudioClip> clips)
        {
            if (!context.arrays.TryGetValue(clips, out var array))
                context.arrays.Add(clips, array = clips.Values.ToArray());
            return array;
        }

        public void PreloadAudioClips()
        {
            StopLoading();
            startTime = Time.realtimeSinceStartup;
            firstPlayback = false;
            worstFrame = 0;
            stalls = 0;
            string root = Path.Combine(Paths.PluginPath, "CustomAudio");
            foreach (string category in new[] { "Music", "SFX", "Ambient" })
                Directory.CreateDirectory(Path.Combine(root, category));
            string[] roots = AudioCatalog.Roots(Paths.PluginPath);
            var ambient = new AudioCatalog(message => Logger.LogWarning(message));
            var sfx = new AudioCatalog(message => Logger.LogWarning(message));
            music.Discover(roots, "Music");
            ambient.Discover(roots, "Ambient");
            sfx.Discover(roots, "SFX");
            Logger.LogInfo($"Catalog: {Time.realtimeSinceStartup - startTime:F3}s, {music.Singles.Count} music clips, {music.Lists.Count} playlists");
            if (asyncLoading.Value)
                loader = new AudioLoader(message => Logger.LogInfo(message), message => Logger.LogWarning(message));

            effectsPending = ambientPending = musicPending = loader != null;
            LoadCategory(sfx, customSFX, customSFXList, false, FinishEffects);
            LoadCategory(ambient, customAmbient, customAmbientList, false, FinishAmbient);
            LoadCategory(music, customMusic, customMusicList, streamMusic.Value, FinishMusic);
            musicRevision++;
            if (loader != null)
            {
                if (music.Lists.TryGetValue("menu", out var menu))
                    loader.Prioritize(menu.Values);
                StartCoroutine(loader.Run());
            }
        }

        private void LoadCategory(AudioCatalog catalog, Dictionary<string, AudioClip> singles,
            Dictionary<string, Dictionary<string, AudioClip>> lists, bool stream, Action finished)
        {
            singles.Clear();
            lists.Clear();
            var groups = catalog.Lists.Values.Distinct().Prepend(catalog.Singles).ToArray();
            int remaining = groups.Sum(group => group.Count);
            if (remaining == 0)
            {
                finished();
                return;
            }

            foreach (var group in groups)
            {
                var clips = group == catalog.Singles ? singles : new Dictionary<string, AudioClip>();
                if (loader == null)
                {
                    LoadClips(group.Values.ToArray(), clips, stream);
                    if (clips.Count != 0)
                        PublishGroup(catalog, group, lists, clips);
                    continue;
                }

                int pending = group.Count;
                foreach (var track in group)
                {
                    loader.Schedule(track.Value, stream, clip =>
                    {
                        if (clip != null)
                        {
                            clips[track.Key] = clip;
                            if (catalog == music)
                                loadedMusic.Add(clip);
                        }
                        bool groupReady = --pending == 0;
                        bool categoryReady = --remaining == 0;
                        if (groupReady && clips.Count != 0)
                        {
                            PublishGroup(catalog, group, lists, clips);
                            if (catalog == music)
                            {
                                musicRevision++;
                                if (group != catalog.Singles && modEnabled.Value)
                                {
                                    var manager = MusicMan.instance;
                                    if (manager)
                                    {
                                        foreach (var track in manager.m_music)
                                            if (customMusicList.TryGetValue(track.m_name, out var playlist) && playlist == clips)
                                                RegisterPlaylist(manager, track, playlist);
                                    }
                                    RefreshEnvironments();
                                }
                            }
                        }
                        if (categoryReady)
                            finished();
                    });
                }
            }

            if (loader == null)
            {
                if (catalog == music)
                    foreach (var clip in singles.Values.Concat(lists.Values.SelectMany(list => list.Values)))
                        loadedMusic.Add(clip);
                finished();
            }
        }

        private static void PublishGroup(AudioCatalog catalog, Dictionary<string, string> group,
            Dictionary<string, Dictionary<string, AudioClip>> lists, Dictionary<string, AudioClip> clips)
        {
            foreach (var pair in catalog.Lists)
                if (pair.Value == group)
                    lists[pair.Key] = clips;
        }

        private static void RegisterPlaylist(MusicMan manager, MusicMan.NamedMusic track, Dictionary<string, AudioClip> clips)
        {
            int key = track.m_name.GetStableHashCode();
            if (manager.m_musicHashes.TryGetValue(key, out var existing) && existing != track)
                return;
            track.m_clips = CachedClips(clips);
            track.m_enabled = true;
            manager.m_musicHashes[key] = track;
        }

        private void PrioritizeMusic(MusicMan.NamedMusic track)
        {
            if (loader == null || !musicPending)
                return;
            if (music.Lists.TryGetValue(track.m_name, out var list))
                loader.Prioritize(list.Values);
            else
                foreach (var clip in track.m_clips)
                    if (clip && music.Singles.TryGetValue(clip.name, out string path))
                        loader.Prioritize(new[] { path });
        }

        private static void ApplyMusic(MusicMan.NamedMusic track)
        {
            if (customMusicList.TryGetValue(track.m_name, out var clips))
            {
                track.m_clips = CachedClips(clips);
                return;
            }
            for (int i = 0; i < track.m_clips.Length; i++)
                if (track.m_clips[i] && customMusic.TryGetValue(track.m_clips[i].name, out var replacement))
                    track.m_clips[i] = replacement;
        }

        private void TrackLocation(MusicLocation location, AudioSource source)
        {
            if (loader == null || !musicPending || customMusic.ContainsKey(source.clip.name) ||
                !music.Singles.TryGetValue(source.clip.name, out string path))
                return;
            loader.Prioritize(new[] { path });
            locations.Add((new WeakReference<MusicLocation>(location), new WeakReference<AudioSource>(source), source.clip));
        }

        private void TrackEffect(Component effect)
        {
            if (effectsPending)
                effects.Add(new WeakReference<Component>(effect));
        }

        private void FinishEffects()
        {
            effectsPending = false;
            foreach (var reference in effects)
            {
                if (!reference.TryGetTarget(out var effect) || !effect || !modEnabled.Value)
                    continue;
                if (effect is ZSFX sound)
                    ZSFX_Awake_Patch.Postfix(sound);
                else if (effect is TeleportWorld portal)
                    TeleportWorld_Awake_Patch.Postfix(portal);
                else if (effect is Fireplace fire)
                    Fireplace_Start_Patch.Postfix(fire);
            }
            effects.Clear();
        }

        private void TrackAmbient(AudioMan ambient)
        {
            if (ambientPending)
                ambients.Add(new WeakReference<AudioMan>(ambient));
        }

        private void FinishAmbient()
        {
            ambientPending = false;
            foreach (var reference in ambients)
                if (reference.TryGetTarget(out var ambient) && ambient && modEnabled.Value)
                    AudioMan_Awake_Patch.Postfix(ambient, ambient.m_randomAmbients, ambient.m_oceanAmbientSource, ambient.m_windLoopSource);
            ambients.Clear();
        }

        private void TrackEnvironment(EnvMan environment)
        {
            if (musicPending && !refreshingEnvironments)
                environments.Add(new WeakReference<EnvMan>(environment));
        }

        private void RefreshEnvironments()
        {
            refreshingEnvironments = true;
            try
            {
                foreach (var reference in environments)
                    if (reference.TryGetTarget(out var environment) && environment)
                        EnvMan_Awake_Patch.Postfix(environment);
            }
            finally
            {
                refreshingEnvironments = false;
            }
        }

        private void FinishMusic()
        {
            musicPending = false;
            environments.Clear();
        }

        private void Update()
        {
            if (!modEnabled.Value)
                return;
            for (int i = locations.Count - 1; i >= 0; i--)
            {
                var pending = locations[i];
                if (!pending.location.TryGetTarget(out var location) || !location ||
                    !pending.source.TryGetTarget(out var source) || !source || source.clip != pending.original ||
                    location.m_audioSource != source)
                {
                    locations.RemoveAt(i);
                    continue;
                }
                if (customMusic.TryGetValue(pending.original.name, out var replacement))
                {
                    if (source.isPlaying)
                        continue;
                    source.clip = replacement;
                    location.m_baseVolume *= locationVolmult.Value;
                }
                else if (musicPending)
                    continue;
                locations.RemoveAt(i);
            }

            if (firstPlayback)
                return;
            worstFrame = Math.Max(worstFrame, Time.unscaledDeltaTime);
            if (Time.unscaledDeltaTime > 0.05f)
                stalls++;
            var player = MusicMan.instance;
            if (player && player.m_musicSource && player.m_musicSource.isPlaying &&
                player.m_musicSource.timeSamples > 0 && loadedMusic.Contains(player.m_musicSource.clip))
            {
                firstPlayback = true;
                Logger.LogInfo($"First custom playback: {Time.realtimeSinceStartup - startTime:F3}s, worst frame={worstFrame:F3}s, stalls={stalls}, {loader?.Stats}");
            }
        }

        private void StopLoading()
        {
            loader?.Dispose();
            loader = null;
            effects.Clear();
            ambients.Clear();
            environments.Clear();
            locations.Clear();
            arrays.Clear();
            loadedMusic.Clear();
        }

        private void OnDestroy() => StopLoading();
    }
}
