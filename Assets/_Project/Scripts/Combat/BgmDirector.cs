using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision13 background music. One director lives across scene loads (the prologue's music flows into the battle
    /// scene's crossfade); a BgmDirector placed in another scene only hands its settings / clips over and removes itself,
    /// so the same music never plays twice. The track follows the game state on its own:
    ///   prologue scene -> Prologue | battle title -> silence | fighting -> Battle (Enraged once the kaiju reached phase 2)
    ///   | kaiju dead -> Victory | robot lost / city lost -> Defeat | lab scenes -> silence unless a lab forces a track.
    /// Changes crossfade over <see cref="crossfade"/> s (unscaled time: slow motion never stalls it). Pause: the game's
    /// AudioListener.pause halts the music with everything else and Resume continues it where it was. Restart reloads the
    /// battle: the director stays and returns to Battle. BGM and SFX volumes are separate (SFX = CombatFX.masterVolume).
    /// Clips are plain AudioClips (Assets/_Project/Audio/BGM) - swap them for final music without code changes.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class BgmDirector : MonoBehaviour
    {
        public enum Track { None, Prologue, Battle, Enraged, Victory, Defeat }

        [Header("Clips (Assets/_Project/Audio/BGM/Metal - CC0 metal guitar tracks, see Audio/AUDIO_CREDITS.md)")]
        public AudioClip prologue;
        public AudioClip battle, enraged, victory, defeat;
        [Tooltip("Revision18: where each track starts (s). Victory skips the soft intro of its source so the band kicks in " +
                 "with the victory cinematic (the long fade-out stays).")]
        public float prologueStart, battleStart, enragedStart, victoryStart = 56f, defeatStart;

        [Header("Battle candidates (Revision19, VFXLab A/B; 'battle' above is the one the game uses)")]
        public AudioClip[] battleCandidates;
        public float[] battleCandidateGains;
        public string[] battleCandidateNames;
        /// <summary>Labs: play battle candidate i instead of 'battle' (-1 = the default). The next Battle start applies it.</summary>
        public static int BattleOverride { get; set; } = -1;

        [Header("Backup: Revision13 synthesized tracks (A/B in VFXLab)")]
        public AudioClip synthPrologue;
        public AudioClip synthBattle, synthEnraged, synthVictory, synthDefeat;
        public float synthPrologueGain = 1f, synthBattleGain = 1f, synthEnragedGain = 1f, synthVictoryGain = 1f, synthDefeatGain = 1f;
        /// <summary>Labs: play the synthesized backup set instead of the metal tracks (the next track change applies it).</summary>
        public static bool UseSynthBackup { get; set; }

        [Header("Mix")]
        [Range(0f, 1f)] public float bgmVolume = 0.35f;
        [Tooltip("Sound effects volume (drives CombatFX.masterVolume).")]
        [Range(0f, 1f)] public float sfxVolume = 0.8f;
        [Tooltip("Crossfade between tracks (s).")]
        public float crossfade = 1.5f;
        [Tooltip("Per-track gain on top of bgmVolume (the prologue / defeat pieces are quieter by design).")]
        public float prologueGain = 1f, battleGain = 1f, enragedGain = 1f, victoryGain = 1f, defeatGain = 1f;

        [Header("Ducking (Revision14)")]
        [Tooltip("Music level during a big hit (fraction), and how long it takes to come back (s).")]
        [Range(0.2f, 1f)] public float duckLevel = 0.6f;
        public float duckRecover = 0.6f;
        [Tooltip("Master switch for ducking.")]
        public bool ducking = true;
        private float duck = 1f, duckHoldUntil;

        /// <summary>
        /// Big hit / blast: the music dips to <paramref name="level"/> (default duckLevel) for <paramref name="hold"/> s,
        /// then recovers over duckRecover s. Overlapping calls keep the deepest dip (no stacking below it).
        /// </summary>
        public static void Duck(float level = -1f, float hold = 0.08f)
        {
            var d = Instance;
            if (!d || !d.ducking) return;
            float l = level > 0f ? level : d.duckLevel;
            d.duck = Mathf.Min(d.duck, Mathf.Clamp01(l));
            d.duckHoldUntil = Mathf.Max(d.duckHoldUntil, Time.unscaledTime + Mathf.Max(0f, hold));
        }

        /// <summary>Current duck factor (1 = full music).</summary>
        public float DuckFactor => duck;

        public static BgmDirector Instance { get; private set; }
        /// <summary>Track playing (or fading in) now.</summary>
        public Track Current => current;
        /// <summary>Labs: force a track (None = follow the game state again).</summary>
        public static Track? Forced { get; set; }

        private AudioSource[] voices;
        private int active;
        private Track current = Track.None;
        private float[] gain = new float[2];
        private float[] target = new float[2];
        private float[] trackGain = new float[2];
        private System.Type prologueType;
        private float lastSfx = -1f;

        private void Awake()
        {
            if (Instance && Instance != this)
            {
                Instance.Adopt(this); // the persistent one keeps playing; this scene's settings / clips fill any gaps
                Destroy(gameObject);
                return;
            }
            Instance = this;
            transform.SetParent(null, false);
            DontDestroyOnLoad(gameObject);
            voices = new AudioSource[2];
            for (int i = 0; i < 2; i++)
            {
                var a = gameObject.AddComponent<AudioSource>();
                a.playOnAwake = false;
                a.spatialBlend = 0f;
                a.priority = 0;
                a.volume = 0f;
                a.ignoreListenerPause = false; // pause menu = music paused too
                voices[i] = a;
            }
            prologueType = System.Type.GetType("CowMeat.Combat.PrologueDirectorR5");
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void Adopt(BgmDirector other)
        {
            if (!prologue) prologue = other.prologue;
            if (!battle) battle = other.battle;
            if (!enraged) enraged = other.enraged;
            if (!victory) victory = other.victory;
            if (!defeat) defeat = other.defeat;
            if (!synthPrologue) synthPrologue = other.synthPrologue;
            if (!synthBattle) synthBattle = other.synthBattle;
            if (!synthEnraged) synthEnraged = other.synthEnraged;
            if (!synthVictory) synthVictory = other.synthVictory;
            if (!synthDefeat) synthDefeat = other.synthDefeat;
            if (battleCandidates == null || battleCandidates.Length == 0)
            {
                battleCandidates = other.battleCandidates;
                battleCandidateGains = other.battleCandidateGains;
                battleCandidateNames = other.battleCandidateNames;
            }
        }

        private bool Synth => UseSynthBackup;

        private AudioClip Candidate() =>
            battleCandidates != null && BattleOverride >= 0 && BattleOverride < battleCandidates.Length ? battleCandidates[BattleOverride] : null;

        private float CandidateGain() =>
            battleCandidateGains != null && BattleOverride >= 0 && BattleOverride < battleCandidateGains.Length ? battleCandidateGains[BattleOverride] : 1f;

        /// <summary>Name of what the Battle slot plays now (labs).</summary>
        public string BattleName
        {
            get
            {
                if (Synth) return "synth backup";
                int i = Candidate() ? BattleOverride : battleCandidates != null ? System.Array.IndexOf(battleCandidates, battle) : -1;
                string n = i >= 0 && battleCandidateNames != null && i < battleCandidateNames.Length ? battleCandidateNames[i] : battle ? battle.name : "-";
                return Candidate() ? n : n + "  (default)";
            }
        }

        /// <summary>Name of the phase-2 (Enraged) piece (labs): the candidate name when it is one of the battle candidates.</summary>
        public string EnragedName
        {
            get
            {
                if (Synth) return "synth backup";
                int i = battleCandidates != null && enraged ? System.Array.IndexOf(battleCandidates, enraged) : -1;
                return i >= 0 && battleCandidateNames != null && i < battleCandidateNames.Length ? battleCandidateNames[i] : enraged ? enraged.name : "-";
            }
        }

        private AudioClip ClipOf(Track t)
        {
            switch (t)
            {
                case Track.Prologue: return Synth && synthPrologue ? synthPrologue : prologue;
                case Track.Battle: return Synth && synthBattle ? synthBattle : Candidate() ? Candidate() : battle;
                case Track.Enraged: return Synth && synthEnraged ? synthEnraged : enraged ? enraged : battle;
                case Track.Victory: return Synth && synthVictory ? synthVictory : victory;
                case Track.Defeat: return Synth && synthDefeat ? synthDefeat : defeat;
            }
            return null;
        }

        private float GainOf(Track t)
        {
            switch (t)
            {
                case Track.Prologue: return Synth && synthPrologue ? synthPrologueGain : prologueGain;
                case Track.Battle: return Synth && synthBattle ? synthBattleGain : Candidate() ? CandidateGain() : battleGain;
                case Track.Enraged: return Synth && synthEnraged ? synthEnragedGain : enragedGain;
                case Track.Victory: return Synth && synthVictory ? synthVictoryGain : victoryGain;
                case Track.Defeat: return Synth && synthDefeat ? synthDefeatGain : defeatGain;
            }
            return 0f;
        }

        private float StartOf(Track t)
        {
            if (Synth) return 0f;
            switch (t)
            {
                case Track.Prologue: return prologueStart;
                case Track.Battle: return battleStart;
                case Track.Enraged: return enragedStart;
                case Track.Victory: return victoryStart;
                case Track.Defeat: return defeatStart;
            }
            return 0f;
        }

        /// <summary>Labs: restart the current track (after flipping UseSynthBackup) so the comparison is immediate.</summary>
        public void Replay()
        {
            var t = current;
            current = Track.None;
            if (t != Track.None) SwitchTo(t);
        }

        private static bool Loops(Track t) => t == Track.Battle || t == Track.Enraged;

        /// <summary>What should be playing now, from the scene / battle state.</summary>
        private Track Resolve()
        {
            if (Forced.HasValue) return Forced.Value;
            if (prologueType != null && FindObjectOfType(prologueType)) return Track.Prologue;
            var gm = CombatGameManager.Current;
            if (!gm) return Track.None; // labs / other scenes
            if (gm.State == CombatGameManager.Result.Victory) return Track.Victory;
            if (gm.State == CombatGameManager.Result.Defeat) return Track.Defeat;
            if (CombatGameManager.OnTitle) return Track.None;
            var k = CowMeat.Kaiju.KaijuController.Instance;
            return k && k.IsEnraged ? Track.Enraged : Track.Battle;
        }

        private void Update()
        {
            if (sfxVolume != lastSfx && CombatFX.Instance)
            {
                lastSfx = sfxVolume;
                CombatFX.Instance.masterVolume = sfxVolume;
            }
            var want = Resolve();
            if (want != current) SwitchTo(want);

            float dt = Time.unscaledDeltaTime;
            if (AudioListener.pause) { duck = 1f; duckHoldUntil = 0f; } // pause / resume never leaves the music dipped
            else if (Time.unscaledTime >= duckHoldUntil) duck = Mathf.MoveTowards(duck, 1f, dt * (1f - duckLevel) / Mathf.Max(0.05f, duckRecover));
            float rate = 1f / Mathf.Max(0.05f, crossfade);
            for (int i = 0; i < 2; i++)
            {
                gain[i] = Mathf.MoveTowards(gain[i], target[i], rate * dt);
                var v = voices[i];
                v.volume = gain[i] * bgmVolume * trackGain[i] * duck;
                if (gain[i] <= 0f && target[i] <= 0f && v.isPlaying && !AudioListener.pause) v.Stop();
            }
        }

        private void SwitchTo(Track t)
        {
            current = t;
            if (Time.unscaledTime >= duckHoldUntil) duck = 1f; // a new track starts at full level unless a dip is being held (enrage roar)
            var clip = ClipOf(t);
            // the old voice fades out, the other one fades the new track in from its start
            target[active] = 0f;
            if (!clip) return;
            active = 1 - active;
            var v = voices[active];
            v.clip = clip;
            v.loop = Loops(t);
            v.time = Mathf.Clamp(StartOf(t), 0f, Mathf.Max(0f, clip.length - 1f));
            gain[active] = 0f;
            target[active] = 1f;
            trackGain[active] = GainOf(t);
            v.Play();
        }
    }
}
