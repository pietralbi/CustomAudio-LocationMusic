using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Networking;


namespace CustomAudio
{
    [BepInPlugin("aedenthorn.CustomAudio", ModName, "1.5.14")]
    public partial class BepInExPlugin : BaseUnityPlugin
    {
        public static ConfigEntry<bool> isDebug = null!;
        public static ConfigEntry<bool> modEnabled = null!;
        public static ConfigEntry<bool> dumpInfo = null!;
        public static ConfigEntry<float> musicVol = null!;
        public static ConfigEntry<float> ambientVol = null!;
        public static ConfigEntry<float> locationVolmult = null!;

        internal const string ModName = "Custom Audio";

        public static Dictionary<string, AudioClip> customMusic = new Dictionary<string, AudioClip>();
        public static Dictionary<string, Dictionary<string, AudioClip>> customMusicList = new Dictionary<string, Dictionary<string, AudioClip>>();
        public static Dictionary<string, AudioClip> customAmbient = new Dictionary<string, AudioClip>();
        public static Dictionary<string, Dictionary<string, AudioClip>> customAmbientList = new Dictionary<string, Dictionary<string, AudioClip>>();
        public static Dictionary<string, AudioClip> customSFX = new Dictionary<string, AudioClip>();
        public static Dictionary<string, Dictionary<string, AudioClip>> customSFXList = new Dictionary<string, Dictionary<string, AudioClip>>();

        public static readonly ManualLogSource CustomAudioLogger = BepInEx.Logging.Logger.CreateLogSource(ModName);


        private static BepInExPlugin context = null!;

        public static void Dbgl(string str = "", bool pref = true)
        {
            if (isDebug.Value)
                CustomAudioLogger.LogInfo((pref ? typeof(BepInExPlugin).Namespace + " " : "") + str);
        }
        private void Awake()
        {
            context = this;
            modEnabled = Config.Bind<bool>("General", "Enabled", true, "Enable this mod");
            isDebug = Config.Bind<bool>("General", "IsDebug", false, "Show debug log messages in the console");
            dumpInfo = Config.Bind<bool>("General", "DumpInfo", false, "Dump audio info to the console");
            musicVol = Config.Bind<float>("General", "MusicVol", 0.6f, "Music volume, 0.0 - 1.0");
            locationVolmult = Config.Bind<float>("General", "LocationVol", 1.0f, "Location music volume multiplier. 1.0 preserves the original volume.");
            ambientVol = Config.Bind<float>("General", "AmbientVol", 0.3f, "Ambient volume");

            streamMusic = Config.Bind("General", "StreamMusic", true, "Stream music from disk. Restart to apply.");
            asyncLoading = Config.Bind("General", "AsyncLoading", false, "Experimental background loading. Restart to apply.");
            if (!modEnabled.Value)
                return;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Harmony.CreateAndPatchAll(Assembly.GetExecutingAssembly(), null);
            PreloadAudioClips();
            Logger.LogInfo($"Audio initialization completed in {timer.Elapsed.TotalSeconds:F2}s (stream music: {streamMusic.Value}, async: {asyncLoading.Value}).");

        }


        public void CollectAudioFiles(string path, Dictionary<string, AudioClip> customDict, Dictionary<string, Dictionary<string, AudioClip>> customDictDict)
        {
            bool stream = customDict == customMusic && streamMusic.Value;
            LoadClips(Directory.GetFiles(path), customDict, stream);
            var aliases = new Dictionary<string, string>();
            foreach (string folder in Directory.EnumerateDirectories(path))
            {
                string name = Path.GetFileName(folder);
                string[] files = Directory.GetFiles(folder);
                if (files.Length == 1 && Path.GetExtension(files[0]).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    aliases[name] = Path.GetFileNameWithoutExtension(files[0]);
                    continue;
                }

                var clips = new Dictionary<string, AudioClip>();
                LoadClips(files, clips, stream);
                if (clips.Count > 0)
                    customDictDict[name] = clips;
            }

            foreach (var alias in aliases)
            {
                if (customDictDict.TryGetValue(alias.Value, out var clips))
                    customDictDict[alias.Key] = clips;
            }
        }

        private ConfigEntry<bool> streamMusic = null!;

        private void LoadClips(string[] files, Dictionary<string, AudioClip> clips, bool stream)
        {
            const int batchSize = 4;
            var pending = new List<(string file, UnityWebRequest request)>(batchSize);
            foreach (string file in files)
            {
                string extension = Path.GetExtension(file);
                if (extension.Length == 0 || extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
                    || extension.Equals(".meta", StringComparison.OrdinalIgnoreCase)
                    || clips.ContainsKey(Path.GetFileNameWithoutExtension(file)))
                    continue;

                UnityWebRequest? request = null;
                try
                {
                    request = UnityWebRequestMultimedia.GetAudioClip(new Uri(file).AbsoluteUri, AudioType.UNKNOWN);
                    ((DownloadHandlerAudioClip)request.downloadHandler).streamAudio = stream;
                    request.SendWebRequest();
                    pending.Add((file, request));
                }
                catch (Exception ex)
                {
                    request?.Dispose();
                    Logger.LogWarning($"Cannot load {file}: {ex.Message}");
                }

                if (pending.Count == batchSize)
                    FinishBatch(pending, clips);
            }
            FinishBatch(pending, clips);
        }

        private void FinishBatch(List<(string file, UnityWebRequest request)> pending, Dictionary<string, AudioClip> clips)
        {
            foreach (var (file, request) in pending)
            {
                using (request)
                {
                    try
                    {
                        while (!request.isDone)
                            System.Threading.Thread.Sleep(1);

                        if (request.result != UnityWebRequest.Result.Success)
                        {
                            Logger.LogWarning($"Cannot load {file}: {request.error}");
                            continue;
                        }

                        AudioClip clip = DownloadHandlerAudioClip.GetContent(request);
                        if (clip == null)
                        {
                            Logger.LogWarning($"No audio clip in {file}");
                            continue;
                        }

                        string name = Path.GetFileNameWithoutExtension(file);
                        if (clips.ContainsKey(name))
                        {
                            Destroy(clip);
                            continue;
                        }
                        clip.name = name;
                        clips.Add(name, clip);
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarning($"Cannot load {file}: {ex.Message}");
                    }
                }
            }
            pending.Clear();
        }
        public static string GetZSFXName(ZSFX zfx)
        {
            string name = zfx.name;
            char[] anyOf = new char[]
            {
            '(',
            ' '
            };
            int num = name.IndexOfAny(anyOf);
            if (num != -1)
            {
                return name.Remove(num);
            }
            return name;
        }
        private static void AddMusicList(EnvMan envMan, int index, string which)
        {
            string name = envMan.m_environments[index].m_name + which;
            if (!MusicMan.instance || !customMusicList.TryGetValue(name, out var clips) || clips.Count == 0)
                return;
            switch (which)
            {
                case "Morning":
                    envMan.m_environments[index].m_musicMorning = name;
                    break;
                case "Day":
                    envMan.m_environments[index].m_musicDay = name;
                    break;
                case "Evening":
                    envMan.m_environments[index].m_musicEvening = name;
                    break;
                case "Night":
                    envMan.m_environments[index].m_musicNight = name;
                    break;
            }
            var manager = MusicMan.instance;
            var track = manager.m_music.FirstOrDefault(m => m.m_name == name);
            if (track == null)
            {
                track = new MusicMan.NamedMusic
                {
                    m_name = name, m_loop = Settings.ContinousMusic, m_ambientMusic = true, m_resume = true
                };
                manager.m_music.Add(track);
            }
            RegisterPlaylist(manager, track, clips);
        }
        [HarmonyPatch(typeof(ZSFX), "Awake")]
        static class ZSFX_Awake_Patch
        {
            internal static void Postfix(ZSFX __instance)
            {
                if (!modEnabled.Value)
                    return;
                context.TrackEffect(__instance);
                if (customSFX.Count == 0 && customSFXList.Count == 0) return;
                string name = GetZSFXName(__instance);
                if (dumpInfo.Value)
                    Dbgl($"Checking SFX: {name}");
                if (customSFXList.TryGetValue(name, out var dict))
                {
                    if (dumpInfo.Value)
                        Dbgl($"replacing SFX list by name: {name}");
                    __instance.m_audioClips = CachedClips(dict);
                    return;
                }
                if (__instance.m_audioClips != null)
                {
                    for (int i = 0; i < __instance.m_audioClips.Length; i++)
                    {
                        if (__instance.m_audioClips[i] is null)
                            continue;
                        if (dumpInfo.Value)
                            Dbgl($"checking SFX: {name}, clip: {__instance.m_audioClips[i].name}");
                        if (customSFX.TryGetValue(__instance.m_audioClips[i].name, out var dict2))
                        {
                            if (dumpInfo.Value)
                                Dbgl($"replacing SFX: {name}, clip: {__instance.m_audioClips[i].name}");
                            __instance.m_audioClips[i] = dict2;
                        }
                    }
                }
            }
        }

        [HarmonyPatch(typeof(MusicMan), "Awake")]
        static class MusicMan_Awake_Patch
        {
            static void Postfix(MusicMan __instance)
            {
                if (!modEnabled.Value)
                    return;
                var dump = dumpInfo.Value ? new List<string>() : null;

                for (int i = 0; i < __instance.m_music.Count; i++)
                {
                    dump?.Add($"Music list name: {__instance.m_music[i].m_name}");
                    for (int j = 0; j < __instance.m_music[i].m_clips.Length; j++)
                    {
                        if (!__instance.m_music[i].m_clips[j])
                            continue;

                        dump?.Add($"\ttrack name: {__instance.m_music[i].m_clips[j].name}");
                        if (customMusic.ContainsKey(__instance.m_music[i].m_clips[j].name))
                        {
                            if (dumpInfo.Value)
                                CustomAudioLogger.LogInfo($"replacing music: {__instance.m_music[i].m_name}, clip: {__instance.m_music[i].m_clips[j].name}");
                            __instance.m_music[i].m_clips[j] = customMusic[__instance.m_music[i].m_clips[j].name];
                        }
                    }
                    if (customMusicList.ContainsKey(__instance.m_music[i].m_name))
                    {
                        if (dumpInfo.Value)
                            CustomAudioLogger.LogInfo($"replacing music list by name: {__instance.m_music[i].m_name}");
                        RegisterPlaylist(__instance, __instance.m_music[i], customMusicList[__instance.m_music[i].m_name]);
                    }
                }
                if (dumpInfo.Value)
                    CustomAudioLogger.LogInfo(string.Join("\n", dump!));
            }
        }
        [HarmonyPatch(typeof(AudioMan), "Awake")]
        static class AudioMan_Awake_Patch
        {
            internal static void Postfix(AudioMan __instance, List<AudioMan.BiomeAmbients> ___m_randomAmbients, AudioSource ___m_oceanAmbientSource, AudioSource ___m_windLoopSource)
            {
                if (!modEnabled.Value)
                    return;
                var dump = dumpInfo.Value ? new List<string>() : null;

                context.TrackAmbient(__instance);
                for (int i = 0; i < ___m_randomAmbients.Count; i++)
                {
                    dump?.Add($"Ambient list name: {___m_randomAmbients[i].m_name}");

                    dump?.Add($"\tAmbient tracks: (use {___m_randomAmbients[i].m_name})");
                    for (int j = 0; j < ___m_randomAmbients[i].m_randomAmbientClips.Count; j++)
                    {
                        if (!___m_randomAmbients[i].m_randomAmbientClips[j]) continue;
                        dump?.Add($"\t\ttrack name: {___m_randomAmbients[i].m_randomAmbientClips[j].name}");

                        //Dbgl($"checking ambient: { ___m_randomAmbients[i].m_name}, clip: {___m_randomAmbients[i].m_randomAmbientClips[j].name}");
                        if (customAmbient.ContainsKey(___m_randomAmbients[i].m_randomAmbientClips[j].name))
                        {
                            CustomAudioLogger.LogInfo($"replacing ambient: {___m_randomAmbients[i].m_name}, clip: {___m_randomAmbients[i].m_randomAmbientClips[j].name}");
                            ___m_randomAmbients[i].m_randomAmbientClips[j] = customAmbient[___m_randomAmbients[i].m_randomAmbientClips[j].name];
                        }
                    }
                    dump?.Add($"\tAmbient day tracks: (use {___m_randomAmbients[i].m_name}_day)");
                    for (int j = 0; j < ___m_randomAmbients[i].m_randomAmbientClipsDay.Count; j++)
                    {
                        if (__instance.m_randomAmbients[i].m_randomAmbientClipsDay[j] == null)
                            continue;

                        dump?.Add($"\t\ttrack name: {___m_randomAmbients[i].m_randomAmbientClipsDay[j].name}");

                        //Dbgl($"checking ambient day: { ___m_randomAmbients[i].m_name}, clip: {___m_randomAmbients[i].m_randomAmbientClipsDay[j].name}");
                        if (customAmbient.ContainsKey(___m_randomAmbients[i].m_randomAmbientClipsDay[j].name))
                        {
                            CustomAudioLogger.LogInfo($"replacing ambient day: {___m_randomAmbients[i].m_name}, clip: {___m_randomAmbients[i].m_randomAmbientClipsDay[j].name}");
                            ___m_randomAmbients[i].m_randomAmbientClipsDay[j] = customAmbient[___m_randomAmbients[i].m_randomAmbientClipsDay[j].name];
                        }
                    }
                    dump?.Add($"\tAmbient night tracks: (use {___m_randomAmbients[i].m_name}_night)");
                    for (int j = 0; j < ___m_randomAmbients[i].m_randomAmbientClipsNight.Count; j++)
                    {
                        if (__instance.m_randomAmbients[i].m_randomAmbientClipsNight[j] == null)
                            continue;

                        dump?.Add($"\t\ttrack name: {___m_randomAmbients[i].m_randomAmbientClipsNight[j].name}");

                        //Dbgl($"checking ambient night: { ___m_randomAmbients[i].m_name}, clip: {___m_randomAmbients[i].m_randomAmbientClipsNight[j].name}");
                        if (customAmbient.ContainsKey(___m_randomAmbients[i].m_randomAmbientClipsNight[j].name))
                        {
                            CustomAudioLogger.LogInfo($"replacing ambient night: {___m_randomAmbients[i].m_name}, clip: {___m_randomAmbients[i].m_randomAmbientClipsNight[j].name}");
                            ___m_randomAmbients[i].m_randomAmbientClipsNight[j] = customAmbient[___m_randomAmbients[i].m_randomAmbientClipsNight[j].name];
                        }
                    }
                    if (customAmbientList.ContainsKey(___m_randomAmbients[i].m_name + "_day"))
                    {
                        CustomAudioLogger.LogInfo($"replacing ambient day list by name: {___m_randomAmbients[i].m_name}_day");
                        ___m_randomAmbients[i].m_randomAmbientClipsDay = customAmbientList[___m_randomAmbients[i].m_name + "_day"].Values.ToList();
                    }
                    if (customAmbientList.ContainsKey(___m_randomAmbients[i].m_name + "_night"))
                    {
                        CustomAudioLogger.LogInfo($"replacing ambient night list by name: {___m_randomAmbients[i].m_name + "_night"}");
                        ___m_randomAmbients[i].m_randomAmbientClipsNight = customAmbientList[___m_randomAmbients[i].m_name + "_night"].Values.ToList();
                    }
                    if (customAmbientList.ContainsKey(___m_randomAmbients[i].m_name))
                    {
                        CustomAudioLogger.LogInfo($"replacing ambient list by name: {___m_randomAmbients[i].m_name}");
                        ___m_randomAmbients[i].m_randomAmbientClips = customAmbientList[___m_randomAmbients[i].m_name].Values.ToList();
                    }
                }
                if (dumpInfo.Value)
                    CustomAudioLogger.LogInfo(string.Join("\n", dump!));

                if (___m_oceanAmbientSource && customAmbient.ContainsKey("ocean"))
                    ___m_oceanAmbientSource.clip = customAmbient["ocean"];
                if (___m_windLoopSource && customAmbient.ContainsKey("wind"))
                    ___m_windLoopSource.clip = customAmbient["wind"];

            }

        }

        [HarmonyPatch(typeof(MusicLocation), nameof(MusicLocation.Awake))]
        public static class MusicLocation_Awake_Patch
        {
            static void Postfix(MusicLocation __instance, ref AudioSource ___m_audioSource, ref float ___m_baseVolume)
            {
                if (modEnabled.Value && ___m_audioSource != null && ___m_audioSource.clip != null)
                {
                    if (dumpInfo.Value) { 
                        CustomAudioLogger.LogInfo($"Loaded m_audioSource: {___m_audioSource.name}");
                        CustomAudioLogger.LogInfo($"       clip name    : {___m_audioSource.clip.name}");
                        CustomAudioLogger.LogInfo($"       m_baseVolume : {___m_baseVolume}");
                    }

                    context.TrackLocation(__instance, ___m_audioSource);
                    if (!___m_audioSource.isPlaying && customMusic.TryGetValue(___m_audioSource.clip.name, out var replacement) && replacement != ___m_audioSource.clip)
                    {
                        if (dumpInfo.Value)
                            CustomAudioLogger.LogInfo($"replacing music: {___m_audioSource.clip.name}");
                        ___m_audioSource.clip = replacement;
                        ___m_baseVolume *= locationVolmult.Value;
                    }
                }
            }
        }

        [HarmonyPatch(typeof(MusicMan), "UpdateMusic")]
        static class UpdateMusic_Patch
        {
            private static readonly ConditionalWeakTable<MusicMan, PlaybackState> states = new ConditionalWeakTable<MusicMan, PlaybackState>();
            private sealed class PlaybackState
            {
                internal MusicMan.NamedMusic? Last;
                internal string Name = "";
                internal MusicMan.NamedMusic? Requested;
                internal MusicMan.NamedMusic? AppliedTrack;
                internal int AppliedRevision;
            }

            static void Prefix(MusicMan __instance, ref MusicMan.NamedMusic ___m_currentMusic, ref MusicMan.NamedMusic ___m_queuedMusic, AudioSource ___m_musicSource)
            {
                if (!modEnabled.Value || ___m_musicSource == null)
                    return;

                var state = states.GetValue(__instance, _ => new PlaybackState());

                if (___m_musicSource.clip != null && state.Name != ___m_musicSource.clip.name)
                {
                    if (dumpInfo.Value)
                        Dbgl($"Switching music from {state.Name} to {___m_musicSource.clip.name}");
                    state.Name = ___m_musicSource.clip.name;
                }
                if (___m_queuedMusic == null && !___m_musicSource.isPlaying && Settings.ContinousMusic)
                {
                    if (state.Last != null)
                    {
                        state.Last.m_lastPlayedTime = 0;
                        ___m_queuedMusic = state.Last;
                        state.Last = null;
                    }
                    else if (___m_currentMusic != null)
                        state.Last = ___m_currentMusic;
                    else
                        state.Last = null;
                }
                else
                    state.Last = null;
                if (___m_queuedMusic != null)
                {
                    ___m_queuedMusic.m_volume = musicVol.Value;
                    if (state.Requested != ___m_queuedMusic)
                    {
                        context.PrioritizeMusic(___m_queuedMusic);
                        state.Requested = ___m_queuedMusic;
                    }
                    if (state.AppliedRevision != context.musicRevision || state.AppliedTrack != ___m_queuedMusic)
                    {
                        ApplyMusic(___m_queuedMusic);
                        state.AppliedRevision = context.musicRevision;
                        state.AppliedTrack = ___m_queuedMusic;
                    }
                }
                else
                    state.Requested = null;

                if (___m_musicSource.isPlaying)
                {
                    if (___m_queuedMusic != null && ___m_musicSource.loop)
                    {
                        Dbgl($"queued {___m_queuedMusic?.m_name}, setting {___m_musicSource.name} loop to false");
                        ___m_musicSource.loop = false;
                    }
                }
            }
        }


        [HarmonyPatch(typeof(AudioMan), "QueueAmbientLoop")]
        static class QueueAmbientLoop_Patch
        {
            static void Prefix(ref float ___m_queuedAmbientVol, ref float ___m_ambientVol, ref float vol)
            {
                if (!modEnabled.Value)
                    return;
                vol = ambientVol.Value;
                ___m_ambientVol = ambientVol.Value;
                ___m_queuedAmbientVol = ambientVol.Value;
            }
        }

        [HarmonyPatch(typeof(EnvMan), "Awake")]
        static class EnvMan_Awake_Patch
        {
            internal static void Postfix(EnvMan __instance)
            {
                if (!modEnabled.Value)
                    return;

                context.TrackEnvironment(__instance);
                for (int i = 0; i < __instance.m_environments.Count; i++)
                {
                    if (customMusicList.ContainsKey(__instance.m_environments[i].m_name + "Morning"))
                        AddMusicList(__instance, i, "Morning");
                    if (customMusicList.ContainsKey(__instance.m_environments[i].m_name + "Day"))
                        AddMusicList(__instance, i, "Day");
                    if (customMusicList.ContainsKey(__instance.m_environments[i].m_name + "Evening"))
                        AddMusicList(__instance, i, "Evening");
                    if (customMusicList.ContainsKey(__instance.m_environments[i].m_name + "Night"))
                        AddMusicList(__instance, i, "Night");
                }
            }
        }

        [HarmonyPatch(typeof(TeleportWorld), "Awake")]
        static class TeleportWorld_Awake_Patch
        {
            internal static void Postfix(TeleportWorld __instance)
            {
                if (!modEnabled.Value)
                    return;
                context.TrackEffect(__instance);
                if (customSFX.ContainsKey("portal"))
                {
                    AudioSource source = __instance.GetComponentInChildren<AudioSource>();
                    if (!source || source.clip == customSFX["portal"]) return;
                    source.clip = customSFX["portal"];
                    source.gameObject.SetActive(false);
                    source.gameObject.SetActive(true);

                }
            }
        }

        [HarmonyPatch(typeof(Fireplace), "Start")]
        static class Fireplace_Start_Patch
        {
            private static void SetFireClip(GameObject target, string name)
            {
                if (!target) return;
                var source = target.GetComponentInChildren<AudioSource>();
                if (source && !source.isPlaying)
                    source.clip = customSFX[name];
            }

            internal static void Postfix(Fireplace __instance)
            {
                if (!modEnabled.Value)
                    return;
                context.TrackEffect(__instance);
                if (__instance.name.Contains("groundtorch") && customSFX.ContainsKey("groundtorch"))
                {
                    Dbgl("Replacing ground torch audio");
                    SetFireClip(__instance.m_enabledObject, "groundtorch");
                }
                else if (__instance.name.Contains("walltorch") && customSFX.ContainsKey("walltorch"))
                {
                    Dbgl("Replacing walltorch audio");
                    if (__instance.m_enabledObjectHigh?.GetComponentInChildren<AudioSource>())
                        __instance.m_enabledObjectHigh.GetComponentInChildren<AudioSource>().clip = customSFX["walltorch"];
                    else if (__instance.m_enabledObject?.GetComponentInChildren<AudioSource>())
                        __instance.m_enabledObject.GetComponentInChildren<AudioSource>().clip = customSFX["walltorch"];
                }
                else if (__instance.name.Contains("fire_pit") && customSFX.ContainsKey("fire_pit"))
                {
                    Dbgl("Replacing fire_pit audio");
                    SetFireClip(__instance.m_enabledObjectHigh, "fire_pit");
                }
                else if (__instance.name.Contains("bonfire") && customSFX.ContainsKey("bonfire"))
                {
                    Dbgl("Replacing bonfire audio");
                    SetFireClip(__instance.m_enabledObjectHigh, "bonfire");
                }
                else if (__instance.name.Contains("hearth") && customSFX.ContainsKey("hearth"))
                {
                    Dbgl("Replacing hearth audio");
                    SetFireClip(__instance.m_enabledObjectHigh, "hearth");
                }
            }
        }

        [HarmonyPatch(typeof(Terminal), "InputText")]
        static class InputText_Patch
        {
            static bool Prefix(Terminal __instance)
            {
                if (!modEnabled.Value)
                    return true;
                string text = __instance.m_input.text;
                if (text.ToLower().Equals($"{typeof(BepInExPlugin).Namespace.ToLower()} reset"))
                {
                    context.Config.Reload();
                    context.Config.Save();
                    Traverse.Create(__instance).Method("AddString", new object[] { text }).GetValue();
                    Traverse.Create(__instance).Method("AddString", new object[] { $"{context.Info.Metadata.Name} config reloaded" }).GetValue();
                    return false;
                }
                else if (text.ToLower().Equals($"{typeof(BepInExPlugin).Namespace.ToLower()} music"))
                {
                    Traverse.Create(__instance).Method("AddString", new object[] { text }).GetValue();
                    if (EnvMan.instance)
                    {
                        string name;
                        if (Player.m_localPlayer && Player.m_localPlayer.IsSafeInHome())
                        {
                            name = "home";
                        }
                        else
                        {
                            name = EnvMan.instance.GetAmbientMusic();
                        }
                        Dbgl("Current environment: " + EnvMan.instance.GetCurrentEnvironment().m_name);
                        Dbgl("Current music list: " + name + " " + MusicMan.instance.m_music.FirstOrDefault(m => m.m_name == name)?.m_clips.Length);
                    }
                    Dbgl("Vanilla music list names:\n" + string.Join("\n", MusicMan.instance.m_music.Select(m => m.m_name)));
                    if (EnvMan.instance)
                    {

                        List<string> env = new List<string>();
                        for (int i = 0; i < EnvMan.instance.m_environments.Count; i++)
                        {
                            env.Add(EnvMan.instance.m_environments[i].m_name + "Morning");
                            env.Add(EnvMan.instance.m_environments[i].m_name + "Day");
                            env.Add(EnvMan.instance.m_environments[i].m_name + "Evening");
                            env.Add(EnvMan.instance.m_environments[i].m_name + "Night");
                        }
                        Dbgl("Possible music list names:\n" + string.Join("\n", env));
                    }
                    Traverse.Create(__instance).Method("AddString", new object[] { $"{context.Info.Metadata.Name} dumped music names" }).GetValue();
                    return false;
                }
                else if (text.ToLower().Equals($"{typeof(BepInExPlugin).Namespace.ToLower()} env"))
                {
                    Traverse.Create(__instance).Method("AddString", new object[] { text }).GetValue();
                    if (!EnvMan.instance)
                    {
                        Traverse.Create(__instance).Method("AddString", new object[] { "Must be called in-game" }).GetValue();
                        return false;
                    }
                    Dbgl("Current environment: " + EnvMan.instance.GetCurrentEnvironment().m_name);
                    return false;
                }
                return true;
            }
        }
    }
    public class UnityWebRequestAwaiter : INotifyCompletion
    {
        private UnityWebRequestAsyncOperation asyncOp;
        private Action continuation = null!;

        public UnityWebRequestAwaiter(UnityWebRequestAsyncOperation asyncOp)
        {
            this.asyncOp = asyncOp;
            asyncOp.completed += OnRequestCompleted;
            BepInExPlugin.Dbgl("created asyncop");
        }

        public bool IsCompleted
        {
            get
            {
                BepInExPlugin.Dbgl("Is completed get");
                return asyncOp.isDone;
            }
        }

        public void GetResult()
        {
            BepInExPlugin.Dbgl("Get Result");
        }

        public void OnCompleted(Action continuation)
        {
            this.continuation = continuation;

            BepInExPlugin.Dbgl("on completed");
        }

        private void OnRequestCompleted(AsyncOperation obj)
        {
            continuation();
            BepInExPlugin.Dbgl("on request completed");
        }
    }

    public static class ExtensionMethods
    {
        public static UnityWebRequestAwaiter GetAwaiter(this UnityWebRequestAsyncOperation asyncOp)
        {
            return new UnityWebRequestAwaiter(asyncOp);
        }
    }
}
