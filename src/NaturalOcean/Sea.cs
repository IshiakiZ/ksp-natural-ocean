using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Keystone;
using UnityEngine;
using UnityEngine.Rendering;

#if !DEV
[assembly: KSPAssembly("NaturalOcean", 0, 1)]
[assembly: KSPAssemblyDependency("Keystone", 0, 14)]
#endif

namespace NaturalOcean
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class OceanAtStart : MonoBehaviour
    {
        void Awake() { Ocean.Setup(); Spray.Prepare(); Destroy(gameObject); }
    }

    /// <summary>
    /// Natural Ocean: a sea of its own for every world that has one. Asked for on 2026-10-11: "I want the oceans to look as
    /// beautiful as possible ... as realistic as possible ... based on the weather, have the oceans change to be really rocky
    /// seas", with "white water bubbles; mist from waves crashing into each other; oceans or waves that curve over themselves;
    /// basically everything that makes it realistic; seaweed". What real seas do, and how they are drawn, is in
    /// wiki/ksp-natural-ocean/Research.md; what is made so far and what is not, in its Plan.md.
    /// </summary>
#if DEV
    /// <summary>(Development build: what some of the sea's work costs, by name: calls and milliseconds since last asked. For the
    /// 2026-10-24 find: a blow on the sea 25 km off cost the frame some 12 ms for 50 s, the dent's two transforms 25 ms of the
    /// game's thread, Dents.Step.)</summary>
    public static class SeaCosts
    {
        static readonly Dictionary<string, double> ms = new Dictionary<string, double>();
        static readonly Dictionary<string, int> calls = new Dictionary<string, int>();
        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        static int frameWas = -1;
        internal static double Now => clock.Elapsed.TotalMilliseconds;
        internal static void Add(string name, double from)
        {
            ms.TryGetValue(name, out double m); ms[name] = m + (Now - from);
            calls.TryGetValue(name, out int c); calls[name] = c + 1;
        }
        public static string Report()
        {
            int frames = Math.Max(1, Time.frameCount - frameWas);
            var b = new System.Text.StringBuilder("over " + frames + " frames, a frame:");
            foreach (KeyValuePair<string, double> kv in ms)
                b.Append(" | ").Append(kv.Key).Append(' ').Append((kv.Value / frames).ToString("F2")).Append(" ms in ").Append(((double)calls[kv.Key] / frames).ToString("F1")).Append(" calls");
            ms.Clear(); calls.Clear(); frameWas = Time.frameCount;
            return b.ToString();
        }
    }
#endif

    static class Ocean
    {
        public const string Version = "0.4.4";
        public static Mod Page;

        /// <summary>(0.4.4) Whether a sea is drawn in waves just now, for Keystone's anonymous reports, of the players who send them (its 0.18: an older one has no such word).</summary>
        internal static void Tell(bool drawn)
        {
            if (!asked && Page != null)
            {
                asked = true;
                try
                {
                    System.Reflection.MethodInfo says = typeof(Mod).GetProperty("Showing")?.GetSetMethod();
                    if (says != null) showing = (Action<bool?>)Delegate.CreateDelegate(typeof(Action<bool?>), Page, says);
                }
                catch (Exception) { }
            }
            showing?.Invoke(drawn);
        }
        static bool asked;
        static Action<bool?> showing;
        public static Toggle On, Others, Float, Weeds;
        public static Slider Rough, Clear;
        // (the fine details, on the page in Keystone's Advanced view: each sets one of the numbers the sea goes by, and as installed
        // is that number as it was)
        public static Slider Whitecaps, FoamClears, FoamRows, CrestCurl, CrestLip, SprayMuch, LightUnder, LensClimb;

        /// <summary>The settings added after Fine(true) are fine details: on the page only in Keystone's Advanced view, until Fine(false).
        /// (Keystone 0.11.0 has the two views; an older one has neither call, and shows the fine details with the rest.)</summary>
        static void Fine(bool fine) { try { if (fine) Advanced(Page); else Simple(Page); } catch (Exception) { } }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] static void Advanced(Mod page) => page.Advanced();
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] static void Simple(Mod page) => page.Simple();

        static float whiteWas = 1f, clearsWas = 1f, rowsWas = 1f, curlWas = 1f, lipWas = 0.33f, sprayWas = 1f, raysWas = 1f, climbsWas = 2.2f;
        static Waves whiteTo;

        /// <summary>(Each frame of the sea.) The fine details given to the numbers they set, each only when it is changed: as installed
        /// nothing is touched, and the development build's Tune still sets them. The white water is each flight's own waves'.</summary>
        public static void Give(Waves waves)
        {
            if (Whitecaps == null) return;
            float white = (float)Whitecaps;
            if (waves != null && (white != whiteWas || (waves != whiteTo && white != 1f))) { waves.White = white; whiteWas = white; whiteTo = waves; }
            Set(FoamClears, ref clearsWas, ref Foam.Lasts);
            Set(FoamRows, ref rowsWas, ref Foam.Rows);
            Set(CrestCurl, ref curlWas, ref Sea.Curl);
            Set(CrestLip, ref lipWas, ref Sea.Lip);
            Set(SprayMuch, ref sprayWas, ref Spray.Much);
            Set(LightUnder, ref raysWas, ref Sea.Rays);
            float climbs = (float)LensClimb;
            if (climbs != climbsWas) { Sea.Climbs = climbs / 1000f; climbsWas = climbs; }
        }

        static void Set(Slider slider, ref float was, ref float number)
        {
            float v = (float)slider;
            if (v != was) { number = v; was = v; }
        }

        /// <summary>
        /// Whether there is a flight on the sea: the game's FlightGlobals.ready, and also the frame or so it has that false while it
        /// gives the controls to another craft near by (a switch, a docking), the new craft already in place. Taken at its word,
        /// every switch laid the sea flat under whatever floats for a frame (Floating), a jolt to a boat on the waves (found with
        /// the other mods' flash at a switch, 2026-10-25).
        /// </summary>
        public static bool FlightReady
        {
            get
            {
                if (FlightGlobals.ready) { readyFrame = Time.frameCount; return true; }
                Vessel v = FlightGlobals.ActiveVessel;
                return HighLogic.LoadedSceneIsFlight && Time.frameCount - readyFrame <= 5 && v != null && v.loaded && v.mainBody != null;
            }
        }
        static int readyFrame = -100;

        public static void Setup()
        {
            if (Page != null && Kit.Find("Natural Ocean") == Page) return;
            Page = Kit.Register("Natural Ocean", Version, "Realistic ocean with waves, foam and spray.");
            On = Page.Toggle("on", "Natural Ocean", true);
            Rough = Page.Slider("rough", "Wave strength", 1f, 0f, 2f, "x", 2);
            Fine(true);
            Whitecaps = Page.Slider("white", "Whitecaps", 1f, 0f, 3f, "x", 2);
            FoamClears = Page.Slider("foamclears", "Foam fade speed", 1f, 0.25f, 3f, "x", 2);
            FoamRows = Page.Slider("foamrows", "Foam streaks", 1f, 0f, 2f, "x", 2);
            CrestCurl = Page.Slider("curl", "Wave curl", 1f, 0f, 1.5f, "x", 2);
            CrestLip = Page.Slider("lip", "Wave lip size", 0.33f, 0.1f, 0.66f, "", 2);
            SprayMuch = Page.Slider("spray", "Spray", 1f, 0f, 3f, "x", 2);
            Fine(false);
            Clear = Page.Slider("clear", "Water clarity", 1f, 0.3f, 3f, "x", 2);
            Fine(true);
            LightUnder = Page.Slider("rays", "Underwater sun rays", 1f, 0f, 2f, "x", 2);
            LensClimb = Page.Slider("climbs", "Water on the lens edge", 2.2f, 0.5f, 8f, " mm", 1);
            Fine(false);
            Float = Page.Toggle("float", "Craft ride the waves", true);
            Weeds = Page.Toggle("weed", "Seaweed", true);
            Others = Page.Toggle("others", "Hide stock and Scatterer oceans", true);
            // (where the water stands, for every mod through Keystone: a Keystone older than 0.9.0 has no such place, and the mods that
            // want it look this mod up by name as before)
            try { Provide(); } catch (Exception) { }
            try { Faster(); } catch (Exception) { }             // (what "every mod set for speed" sets here; not with a Keystone older than 0.9.0)
        }

        static void Faster() => Page.Faster(Weeds, "False");

        static void Provide() { if (Keystone.Water.Provider == null) Keystone.Water.Provider = new SeaWater(); }

        sealed class SeaWater : Keystone.IWater
        {
            public string Name => "Natural Ocean";
            public float HeightAt(Vector3d world) => Sea.HeightAt(world);
        }
    }

    /// <summary>The sea in flight: the waves, the mesh they move, and what the two are told every frame.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class Sea : MonoBehaviour
    {
        public static string Folder => KSPUtil.ApplicationRootPath + "GameData/NaturalOcean/PluginData/";
        public static string Report = "";
        static Shader shader, foamShader, weedShader, underShader;
        static bool tried;
        static string why = "";
        static Sea instance;

        Waves waves;
        Surface surface;
        /// <summary>
        /// How far the wind is taken to have blown over open water, m: what makes a sea young (short and steep) or grown (long
        /// and high). 400 km grows any wind's sea to its full height.
        /// </summary>
        public static float Reach = 400000f;
        Foam foam;
        Seabed seabed;
        Spray spray;
        Dents dents;
        Wakes wakes;
        Weed weed;
        double foamClock = double.NaN;
        // The sea's own two level axes, kept in the planet's own frame and carried along under the camera without being turned
        // against the ground (so the waves under a boat do not swing round as it sails), and where the point under the camera is on them.
        Vector3d firstFixed, upWas;
        Vector2d at;
        string placedOn = "";
        double clock = 1000.0, utWas = double.NaN;
        SeaState sea;
        bool seaSet;
        readonly Dictionary<Camera, CommandBuffer> grabs = new Dictionary<Camera, CommandBuffer>();
        // The picture the game finished last frame, kept half size with smaller copies, for the sea to mirror: the sky as it
        // really is, with its clouds, the land, a flame. (This frame's cannot be had: the clouds are drawn after the sea.)
        RenderTexture mirror;
        CommandBuffer mirrorGrab;
        Camera mirrorOn;
        Matrix4x4 seenWith, seenBefore;
        bool seenOnce;
        static readonly int idScene = Shader.PropertyToID("_OceanScene");
        internal static readonly int[] IdAt = MakeIds();
        static int[] MakeIds() { var ids = new int[Waves.Patches]; for (int n = 0; n < ids.Length; n++) ids[n] = Shader.PropertyToID("_OceanAt" + n); return ids; }
        // (development build: a sea held for a test)
        static float heldWind = -1f, heldSwell = -1f, heldTo = float.NaN, heldCross = float.NaN;
        static string lightSaid = "";
        /// <summary>(Development build, for finding a fault: 1 leaves out the copy of the picture before the sea (the far camera's, where its picture is kept for the near camera's sea, stays: see FarDepth); 2 leaves other seas alone; 3 hides ours; 4: nothing mirrored from the last picture; 6: the far camera's depth not kept for the near camera's sea; 7: no gusts on the water nor slicks; 11: the last picture read with the camera of the frame before it, as until 2026-11-04 (see Mirror).)</summary>
        public static float Test;
        static readonly int idWeatherShadowSun = Shader.PropertyToID("_WeatherShadowSun");
        static readonly int idDayEye = Shader.PropertyToID("_NaturalLightDayEye");
        /// <summary>The clouds' own light as the weather mod draws them, over the sky a little above the horizon, and how much of it they hide; false where none has been said for ten seconds.</summary>
        static bool Deck(out Color light, out float covers)
        {
            light = Keystone.Weather.CloudLight; covers = Keystone.Weather.CloudLightCover;
            return Keystone.Weather.There && Time.unscaledTime - Keystone.Weather.CloudLightAt < 10f;
        }
        static readonly int idWorld = Shader.PropertyToID("_NaturalLightWorld"), idWorldLight = Shader.PropertyToID("_NaturalLightWorldLight");
        /// <summary>The far sea in the same haze as the land beside it, where Scatterer lays one on the land (2026-12-24; off: the
        /// sky's light over the horizon, thicker the further, as before).</summary>
        internal static bool HazeAsLand = true;
        /// <summary>How bright the Mun (or another world) shows on the sea when it is the sea's light just now; 0 when the sun is (for the readout and tests).</summary>
        internal static float MoonNow;
#if DEV
        /// <summary>(Development build: "off" puts the sea's haze back as it was before 2026-12-24.)</summary>
        public static string LandsHaze(string v) { HazeAsLand = (v ?? "").Trim() != "off"; return "the sea in " + (HazeAsLand ? "the land's haze" : "its own"); }
        /// <summary>(Development build: "off" leaves Scatterer's sea running, drawn with nothing showing, as until 2026-11-05; "always" stops it while this one is drawn on any graphics system, OpenGL too, as from 2026-11-05 to 11-07; anything else stops it on Direct3D only, as now (OtherSeas.StopsHere).)</summary>
        public static string StopScatterer(string v)
        {
            string w = (v ?? "").Trim();
            OtherSeas.Stopping = w != "off"; OtherSeas.EvenOnOpenGL = w == "always";
            return "Scatterer's sea " + (!OtherSeas.Stopping ? "left running, drawn with nothing showing" : OtherSeas.StopsHere ? "stopped where this one is drawn" : "left running on this graphics system, drawn with nothing showing (stopped on Direct3D only: \"always\" stops it here too)");
        }
        /// <summary>(Development build: "off" places the seabed's maps anew point by point as before, anything else in plain loops: see Seabed.Step.)</summary>
        public static string SeabedFast(string v) { Seabed.FastAnew = (v ?? "").Trim() != "off"; return "the seabed placed anew " + (Seabed.FastAnew ? "in plain loops" : "point by point"); }
        /// <summary>(Development build: the seabed's jobs, timed: see Seabed.Jobs.)</summary>
        public static string SeabedJobs() => Seabed.Jobs();
        public static string SeabedGate(string v) { Seabed.GateSweep = (v ?? "").Trim() != "off"; return "the seabed swept " + (Seabed.GateSweep ? "now and then while its points come in" : "all the while, as before 2026-10-20"); }
        /// <summary>(Development build: "1", the seaweed says it stands still on the screen, as until 2026-11-23; anything else, the camera's motion alone, as now: see Weed.Make.)</summary>
        public static string WeedMotion(string v) { Weed.StillOnScreen = (v ?? "").Trim() == "1"; return "the seaweed " + (Weed.StillOnScreen ? "said to stand still on the screen (ForceNoMotion), as until 2026-11-23" : "left to the camera's motion, as now"); }
        /// <summary>(Development build: what is done with the other seas just now, OtherSeas.Report.)</summary>
        public static string Others() => OtherSeas.Report;
        /// <summary>(Development build: a blow on the sea so many km ahead of the camera, "25", or "25 1680" with its megajoules (as
        /// the explosions' warm-up dealt one at every flight's start until 2026-10-24): for timing what a blow far off costs.)</summary>
        public static string StrikeAhead(string arg)
        {
            string[] w = (arg ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            double km = w.Length > 0 ? double.Parse(w[0], System.Globalization.CultureInfo.InvariantCulture) : 25.0;
            float mj = w.Length > 1 ? float.Parse(w[1], System.Globalization.CultureInfo.InvariantCulture) : 1680f;
            Camera cam = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
            CelestialBody body = FlightGlobals.currentMainBody;
            if (cam == null || body == null) return "no camera or world";
            Vector3 up = (Vector3)FlightGlobals.getUpAxis(body, cam.transform.position);
            Vector3 ahead = Vector3.ProjectOnPlane(cam.transform.forward, up).normalized;
            Vector3d far = (Vector3d)cam.transform.position + (Vector3d)ahead * (km * 1000.0);
            double lat = body.GetLatitude(far), lon = body.GetLongitude(far);
            double ground = body.TerrainAltitude(lat, lon);
            Vector3d world = body.GetWorldSurfacePosition(lat, lon, 0.0);
            const float Speed = 60f;
            float tonnes = 2f * mj * 1e6f / (1000f * Speed * Speed);
            Spray.Struck(body, world, tonnes, Speed, -up * Speed, 0f);
            return "struck " + km.ToString("F1") + " km ahead (" + lat.ToString("F3") + ", " + lon.ToString("F3") + ", the ground " + ground.ToString("F0") + " m), " + tonnes.ToString("F0") + " t at " + Speed + " m/s";
        }
        /// <summary>(Development build, the spray's near fade (NearFade): "on" or "off"; "still 1.5 1.2 0.14", one mist puff 1.2 m
        /// across and 0.14 thick held 1.5 m in front of the camera ("still 1.5 1.2 0.14 20 1": 20 degrees up from its look, lit white, not as the puffs are just now); "fly 5 15 1.2 0.14", five flying at the camera at 15 m/s, met
        /// 0.6 s on and every 0.4 s after; "clear", the mist gone; anything else, what the fade's jobs saw last: Spray.PuffsAt.)</summary>
        public static string SprayNear(string arg)
        {
            string[] w = (arg ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string verb = w.Length > 0 ? w[0] : "";
            if (verb == "on" || verb == "off") { NearFade.On = verb == "on"; return "the near fade " + verb; }
            Camera cam = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
            if (instance == null || instance.spray == null || cam == null) return "no spray or camera yet";
            float F(int k, float d) => w.Length > k ? float.Parse(w[k], inv) : d;
            if (verb == "clear") return instance.spray.ClearMist();
            if (verb == "still") return instance.spray.PuffsAt(cam, F(1, 1.5f), F(2, 1.2f), F(3, 0.14f), 1, 0f, F(4, 0f), F(5, -1f));
            if (verb == "fly") return instance.spray.PuffsAt(cam, 0f, F(3, 1.2f), F(4, 0.14f), (int)F(1, 5f), F(2, 15f), 0f, F(5, -1f));
            return "the near fade " + (NearFade.On ? "on" : "off") + "; " + NearFade.Seen();
        }
        /// <summary>(Development build: "1" has a blow's dent worked out on the game's thread every frame, as until 2026-11-10; anything else off it, as now.)</summary>
        public static string DentOnThread(string v) { Dents.OnThread = (v ?? "").Trim() == "1"; return "a dent's picture is worked out " + (Dents.OnThread ? "on the game's thread" : "off the game's thread"); }
        /// <summary>(Development build, 2026-11-19: "after" keeps the sea's picture for mirroring after the post-processing, as until
        /// then; anything else before it, as now (AheadOfFilm). Without putting the sea off and on, as SetTest does: put off and on
        /// in flight, Scatterer's sea came back over it, black by day.)</summary>
        public static string MirrorAfterFilm(string v)
        {
            MirrorAfterFilmAsBefore = (v ?? "").Trim() == "after";
            Sea s = instance;
            if (s != null && s.mirrorOn != null && s.mirrorGrab != null)
            {
                if (MirrorAfterFilmAsBefore) { s.mirrorOn.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, s.mirrorGrab); s.mirrorOn.AddCommandBuffer(CameraEvent.BeforeImageEffects, s.mirrorGrab); }
                else s.orderedAt = float.NegativeInfinity;
            }
            return "the sea's picture for mirroring kept " + (MirrorAfterFilmAsBefore ? "after the post-processing, as until 2026-11-19" : "before the post-processing");
        }
        /// <summary>(Development build, 2026-11-19: the command buffers on the camera the sea's mirror is kept from, at the steps
        /// round the one it is kept at, in the order each step runs them.)</summary>
        public static string MirrorBuffers()
        {
            Camera cam = instance != null ? instance.mirrorOn : null;
            if (cam == null) return "no mirror kept";
            var steps = new List<string>();
            foreach (CameraEvent e in new[] { CameraEvent.AfterForwardAlpha, CameraEvent.BeforeImageEffects, CameraEvent.AfterImageEffects })
            {
                var names = new List<string>();
                foreach (CommandBuffer b in cam.GetCommandBuffers(e)) names.Add(b.name);
                steps.Add(e + ": " + string.Join(", ", names.ToArray()));
            }
            return cam.name + ": " + string.Join(" | ", steps.ToArray()) + " (the post-processing put behind the sea's picture " + filmMoved + " times)";
        }
#endif
        public static string SetTest(string v) { Test = float.Parse(v, System.Globalization.CultureInfo.InvariantCulture); if (instance != null) instance.Off(""); return "test " + Test; }

        void Awake() { instance = this; Ocean.Setup(); Camera.onPreCull += SeenWith; Camera.onPreRender += UnderByWaves; GameEvents.onCrashSplashdown.Add(Crashed); }

        /// <summary>A part has crashed into the water (the game's own event, as the part dies): a splash as big as the blow (Spray.Struck).</summary>
        // (an instance's method: the game's event list reads the handler's owner, and with a static one it throws and adds nothing)
        void Crashed(EventReport report)
        {
            try
            {
                Part p = report != null ? report.origin : null;
                if (p == null || p.vessel == null || Ocean.On == null || !Ocean.On || !Drawn) return;
                Rigidbody rb = p.rb ?? p.Rigidbody;
                Vector3 moving = rb != null ? rb.velocity + (Vector3)Krakensbane.GetFrameVelocity() : (Vector3)p.vessel.srf_velocity;
                // (how long the craft is along the way it is going: a long one coming in at a slant ploughs a longer furrow)
                Vector3 way = moving.sqrMagnitude > 1f ? moving.normalized : Vector3.down;
                float lo = float.MaxValue, hi = float.MinValue;
                foreach (Part q in p.vessel.parts) { if (q == null) continue; float s = Vector3.Dot(q.transform.position, way); if (s < lo) lo = s; if (s > hi) hi = s; }
                float length = hi > lo ? hi - lo + 2f : 2f;
                Spray.Struck(p.vessel.mainBody, (Vector3d)p.transform.position, p.mass + p.GetResourceMass(), moving.magnitude, moving, length);
            }
            catch (Exception ex) { Debug.Log("[Natural Ocean] the crash's splash failed: " + ex); }
        }

        static Shader LoadOne(string file, string name, string system)
        {
            string path = Folder + file + system + ".bundle";
            if (!File.Exists(path)) { why = system == "" ? "a shader of its own (" + path + ") is missing" : "there is no shader for " + SystemInfo.graphicsDeviceType + " yet (only for OpenGL, on Macs and Linux)"; return null; }
            AssetBundle bundle = AssetBundle.LoadFromFile(path);
            if (bundle == null) { why = "a shader of its own did not load (" + file + ")"; return null; }
            Shader found = null;
            foreach (Shader s in bundle.LoadAllAssets<Shader>()) if (s != null && s.name == name && s.isSupported) found = s;
            bundle.Unload(false);
            if (found == null) why = "this graphics card cannot run one of its shaders (" + name + ")";
            return found;
        }

        static void Load()
        {
            tried = true;
            try
            {
                string system = SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLCore ? "" : Application.platform == RuntimePlatform.WindowsPlayer ? "-windows" : Application.platform == RuntimePlatform.LinuxPlayer ? "-linux" : "-mac";
                shader = LoadOne("ocean", "NaturalOcean/Sea", system);
                if (shader != null) foamShader = LoadOne("oceanfoam", "NaturalOcean/Foam", system);
                if (foamShader == null) shader = null;
                // (the seaweed's: the sea is drawn without it if it is not there)
                if (shader != null) { string was = why; weedShader = LoadOne("oceanweed", "NaturalOcean/Weed", system); why = was; }
                // (and the lens in the water: without it the game's own fog under water is left as it is)
                if (shader != null) { string was = why; underShader = LoadOne("oceanunder", "NaturalOcean/Under", system); why = was; }
            }
            catch (Exception ex) { shader = null; why = "its shaders did not load (" + ex.Message + ")"; }
            finally { Kit.Log("Natural Ocean", shader != null ? "the sea's shaders loaded" : "no sea: " + why); }
        }

        void MirrorOff()
        {
            if (mirrorOn != null && mirrorGrab != null) mirrorOn.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, mirrorGrab);
            mirrorOn = null; seenOnce = false; seenWith = Matrix4x4.zero;
        }

        float orderedAt = float.NegativeInfinity;
        static bool MirrorAfterFilmAsBefore;     // (development build: the picture kept after the post-processing, as until 2026-11-19: MirrorAfterFilm)
        static int filmMoved;           // (how many times the post-processing has been put behind the sea's picture: MirrorBuffers)

        /// <summary>
        /// (Since 2026-11-19.) The picture kept for mirroring is to be the scene as lit, before the post-processing's exposure and
        /// grade (TUFX's: Unity's post-processing stack, whose work is all one command buffer, "Post-processing", at the same step
        /// of the same camera). Two command buffers at one step run in the order they were put there, and the stack's is put there
        /// as the camera is made ready, before the sea first keeps its picture: so the sea mirrored the finished picture, exposed
        /// and graded, as if it were the light, and the exposure and the grade were laid on what it mirrored twice. By dawn and by
        /// night, with Natural Light's eye three stops open, the sea sent back some nine times what it mirrored: a sheet of bright
        /// cream under a dark brown sky within a minute of the eye's opening (the sun seven degrees under, filmed 2026-11-19,
        /// br-sea-dawn-a; with nothing mirrored, Test 4, the sea as dark as its sky). Here the stack's buffer, and any after it,
        /// are taken off and put back behind the sea's (the stack puts its own back last whenever it is switched off and on, so
        /// this is looked to once a second). MirrorAfterFilm (development build): left behind it, as before.
        /// </summary>
        void AheadOfFilm(Camera cam)
        {
            if (MirrorAfterFilmAsBefore || mirrorGrab == null || cam == null) return;
            // (by name: the camera hands back buffers of its own that stand for the same ones, never the very objects put there)
            CommandBuffer[] there = cam.GetCommandBuffers(CameraEvent.BeforeImageEffects);
            int film = -1, ours = -1;
            for (int k = 0; k < there.Length; k++)
            {
                if (there[k].name == mirrorGrab.name) ours = k;
                else if (film < 0 && there[k].name == "Post-processing") film = k;
            }
            if (ours < 0 || film < 0 || ours < film) return;
            for (int k = film; k < there.Length; k++) cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, there[k]);
            cam.AddCommandBuffer(CameraEvent.BeforeImageEffects, mirrorGrab);
            for (int k = film; k < there.Length; k++) if (k != ours) cam.AddCommandBuffer(CameraEvent.BeforeImageEffects, there[k]);
            filmMoved++;
        }

        /// <summary>The last camera to draw the scene is made to keep its picture as drawn, before the post-processing and the lens have it (see AheadOfFilm), every frame.</summary>
        void Mirror(Camera cam, Material m)
        {
            int w = Mathf.Max(64, cam.pixelWidth / 2), h = Mathf.Max(64, cam.pixelHeight / 2);
            if (mirror == null || mirror.width != w || mirror.height != h)
            {
                MirrorOff();
                if (mirror != null) { mirror.Release(); Destroy(mirror); }
                mirror = new RenderTexture(w, h, 0, RenderTextureFormat.DefaultHDR, RenderTextureReadWrite.Linear)
                {
                    name = "Natural Ocean: the last picture", useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp
                };
                mirror.Create();
            }
            if (mirrorOn != cam)
            {
                MirrorOff();
                if (mirrorGrab == null) mirrorGrab = new CommandBuffer { name = "Natural Ocean: the picture kept for mirroring" };
                mirrorGrab.Clear();
                mirrorGrab.Blit(BuiltinRenderTextureType.CameraTarget, mirror);
                mirrorGrab.GenerateMips(mirror);
                mirrorGrab.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                cam.AddCommandBuffer(CameraEvent.BeforeImageEffects, mirrorGrab);
                mirrorOn = cam;
                orderedAt = float.NegativeInfinity;
            }
            // (ahead of the post-processing at that step, looked to once a second: see AheadOfFilm)
            if (Time.unscaledTime - orderedAt > 1f)
            {
                orderedAt = Time.unscaledTime;
                AheadOfFilm(cam);
            }
            // (what the camera saw with when it drew the picture the sea will mirror this frame: last frame's. This is set in the
            // frame's LateUpdate, before the camera's onPreCull, so that is the one kept at the last onPreCull, seenWith. Until
            // 2026-11-04 it was the one before that, two frames old (Test 11, the old way): whenever the camera turned, the sea
            // looked for the sky in the wrong place in the picture, by as far as the camera had turned in a frame, and a sea far
            // off near the top of the picture fell off it onto the plain sky, which in rain is far bluer than the sky there: the
            // owner, 2026-11-04, "this blue line ... like a flat plane ocean that's vertical ... when you move your camera very
            // fast downward or sideways"; a light blue band along the horizon on each frame the camera had moved.)
            bool asBefore = Test == 11f;
            Matrix4x4 with = asBefore ? seenBefore : seenWith;
            bool known = asBefore ? seenOnce : seenWith != Matrix4x4.zero;
            m.SetVector("_OceanMirrorX", new Vector4(with.m00, with.m01, with.m02, known ? 1f : 0f));
            m.SetVector("_OceanMirrorY", new Vector4(with.m10, with.m11, with.m12, h / (cam.fieldOfView * Mathf.Deg2Rad)));
            m.SetVector("_OceanMirrorW", new Vector4(with.m30, with.m31, with.m32, Mathf.Max(0, mirror.mipmapCount - 2)));
            m.SetTexture("_OceanMirror", mirror);
        }

        static readonly int idLocalPos = Shader.PropertyToID("_LocalCameraPos"), idLocalDir = Shader.PropertyToID("_LocalCameraDir");

        /// <summary>
        /// The game fogs things under water when the camera is below the sea's own level, by how far below each thing is: the
        /// whole picture or none of it. With the lens's own pass (Lens, below) that fog is kept off altogether: just before
        /// each of the flight's cameras draws, the two values the game's shaders go by (where the camera is with how high it
        /// is, and which way is up with whether it is under) are set to "above". Without that pass (its shader missing) they
        /// are set by the water's height at the camera, so that at least it is the waves the camera is under or not. The
        /// game sets them again every frame.
        /// </summary>
#if DEV
        static int jitterLeft;
        static readonly System.Text.StringBuilder jitterSaid = new System.Text.StringBuilder();
        /// <summary>(development build) "go": note for sixteen camera drawings how far each camera's picture is shifted; anything else: what was noted.</summary>
        public static string Jitters(string what) { if (what == "go") { jitterSaid.Length = 0; jitterLeft = 16; return "noting"; } return jitterSaid.ToString(); }

        // (For the sea flickering grey and blue from 1.5-4 km up, the PC's of 2026-10-25: the sea's place frame by frame. Trace("n")
        // begins; TraceRead() gives a line a frame: the camera's height, the point under it on the sea's axes, whether the axes
        // were begun afresh, and each seabed map's place, its points waiting and those known near the camera.)
        static int traceLeft;
        static bool traceForgot;
        static readonly System.Text.StringBuilder traceSaid = new System.Text.StringBuilder();
        public static string Trace(string frames) { traceSaid.Length = 0; traceLeft = int.TryParse((frames ?? "").Trim(), out int n) ? Mathf.Clamp(n, 1, 5000) : 300; Surface.Tracing = true; return "tracing the sea for " + traceLeft + " frames"; }
        public static string TraceRead() { traceLeft = 0; Surface.Tracing = false; return traceSaid.ToString(); }
        /// <summary>(Development build: every sea of this mod in the scene, by its root object: its rings switched on and drawn, and
        /// whether it is this copy's. A copy of the mod taken out by a development reload may leave its rings behind.)</summary>
        public static string Seas()
        {
            var b = new System.Text.StringBuilder();
            foreach (MeshRenderer r in FindObjectsOfType<MeshRenderer>())
            {
                if (r == null || r.transform.parent == null || r.transform.parent.name != "Natural Ocean: the sea" || r.name != "ring 0") continue;
                Transform root = r.transform.parent;
                int on = 0, drawn = 0;
                foreach (MeshRenderer m in root.GetComponentsInChildren<MeshRenderer>(true)) { if (m.enabled) on++; if (m.enabled && !m.forceRenderingOff) drawn++; }
                bool ours = instance != null && instance.surface != null && instance.surface.Holds(root);
                b.Append(ours ? "this copy's" : "ANOTHER's").Append(" sea (id ").Append(root.gameObject.GetInstanceID()).Append("): rings on ").Append(on).Append(", drawn ").Append(drawn)
                 .Append(", ring 0 at ").Append(((Vector3d)r.transform.position - (FlightGlobals.currentMainBody != null ? FlightGlobals.currentMainBody.position : Vector3d.zero)).magnitude.ToString("F0")).Append(" m from the planet's middle; ");
            }
            return b.Length > 0 ? b.ToString() : "no sea of this mod in the scene";
        }
#endif
        static void UnderByWaves(Camera cam)
        {
            Sea s = instance;
            if (s == null || s.waves == null || s.surface == null || !s.surface.Showing || cam == null || (!Keystone.Names.Is(cam, "Camera 00") && !Keystone.Names.Is(cam, "Camera 01"))) return;
#if DEV
            // (how far each camera's picture is shifted this frame by a smoothing between frames: in points of the picture)
            if (jitterLeft > 0)
            {
                Matrix4x4 j = cam.projectionMatrix, q = cam.nonJitteredProjectionMatrix;
                jitterSaid.Append(Time.frameCount).Append(' ').Append(cam.name).Append(": ").Append(((j.m02 - q.m02) * 0.5f * cam.pixelWidth).ToString("F3")).Append(", ").Append(((j.m12 - q.m12) * 0.5f * cam.pixelHeight).ToString("F3")).Append(cam.useJitteredProjectionMatrixForTransparentRendering ? " (see-through things shifted too); " : " (see-through things not shifted); ");
                jitterLeft--;
            }
#endif
            CelestialBody body = FlightGlobals.currentMainBody;
            if (body == null) return;
            Vector3d eye = (Vector3d)cam.transform.position;
            float under = (float)body.GetAltitude(eye) - HeightAt(eye);
            Vector3 up = (Vector3)FlightGlobals.getUpAxis(body, eye);
            if (under < 0f && s.lensMaterial == null)
            {
                Shader.SetGlobalVector(idLocalPos, new Vector4((float)eye.x, (float)eye.y, (float)eye.z, under));
                Shader.SetGlobalVector(idLocalDir, new Vector4(up.x, up.y, up.z, 1f));
            }
            else
            {
                Shader.SetGlobalVector(idLocalPos, new Vector4(1f, 1f, 1f, 0f));
                Shader.SetGlobalVector(idLocalDir, new Vector4(1f, 1f, 1f, 0f));
            }
            if (s.lensMaterial != null && cam == s.lensOn) s.Lens(cam, body, eye, under, up);
        }

        /// <summary>
        /// The game's own view of being under water, on or off. Below the sea's level (the level, not the waves) the game
        /// dims the sun for everything it draws, the hills above the water too, and tells its shaders to fog by distance:
        /// the whole picture or none of it. Each of the flight's cameras has a part for that, with a switch (fxOn); off, the
        /// scene is drawn as from the air, and the lens's own pass lays the water over what the wet glass sees. Put back on
        /// when the sea is off or has no such pass.
        /// </summary>
        void StockUnder(Camera near, Camera far, bool on)
        {
            if (near != stockNear || far != stockFar)
            {
                stockNear = near; stockFar = far;
                stockUnder[0] = near != null ? near.GetComponent<UnderwaterFog>() : null;
                stockUnder[1] = far != null && far != near ? far.GetComponent<UnderwaterFog>() : null;
            }
            for (int n = 0; n < stockUnder.Length; n++)
                if (stockUnder[n] != null && stockUnder[n].fxOn != on) stockUnder[n].fxOn = on;
        }
        Camera stockNear, stockFar;
        readonly UnderwaterFog[] stockUnder = new UnderwaterFog[2];

        // ---- the lens in the water (tools/shaderpack/oceanunder.glsl)
        Material lensMaterial;
        CommandBuffer lensPass;
        bool fineAtGlass;
        MaterialPropertyBlock lensBlock;
        Camera lensOn;
        /// <summary>The water's own light where the camera is (as light), the sky's low down, and how far one sees through the water (m): set where the sea's light is worked out.</summary>
        Color lensLight, lensSky;
        float lensSees = 30f;
        /// <summary>The sea's two level axes in the scene, as its mesh was laid this frame; the point of the sea under the camera then; where that point is in the four patches of smaller waves; which way the sun is, and how much of it there is.</summary>
        Vector3 lensFirst = Vector3.right, lensSecond = Vector3.forward, lensMid, lensToSun = Vector3.up;
        readonly Vector4[] lensAts = new Vector4[4];
        float lensSunny;
        /// <summary>How far a breaking crest goes over (1: as worked out; 0: not at all).</summary>
        public static float Curl = 1f;
        /// <summary>How large the lip a breaking crest throws is, against how high that size of wave runs (the mean of its highest third).</summary>
        public static float Lip = 0.33f;
        /// <summary>How far past the level at which a crest of its size begins to break it must be squeezed to come over, curling: x
        /// where some of it begins to, y where all of it does. (Breakers on deep water mostly spill; a crest squeezed well past breaking
        /// plunges. Until 2026-10-20 the band was -0.02 to 0.1, and in an ordinary storm no crest ever came over: the curls shown had
        /// been forced on every steep crest. Measured with this band, 12 s filmed from 2.5 m over the water, test 55: a curl in 30% of
        /// the frames at 26 m/s, 3% at 20, none at 12; with -0.14 to -0.02, 5% at 26.)</summary>
        public static Vector2 Plunge = new Vector2(-0.2f, -0.06f);
        /// <summary>1: a crest squeezed past the plunge band comes over without the white water's map having to show white at its line
        /// (that read seldom finds it on the very crest that is steep and sure; with it, no crest came over); 0: as before.</summary>
        public static float PlungeAlone = 1f;
        /// <summary>How much of the sun's light gathered by the waves shows under water (1: as worked out; 0: none).</summary>
        public static float Rays = 1f;
        /// <summary>Whether the lens's pass is laid over the picture this frame (the glass at the water or under it).</summary>
        public static bool LensOn;
        /// <summary>How far up the glass the water climbs at its edge, m (the dark thread along the line: on a wet wall, two or three millimetres).</summary>
        public static float Climbs = 0.0022f;
        /// <summary>(development build) 0: the line taken from the waves' numbers at the camera, as it first was, not from the map of the sea as drawn.</summary>
        public static float Mapped = 1f;
        /// <summary>(development build) one thing of the lens's pass shown alone (oceanunder.glsl); and what the pass last went by.</summary>
        public static float LensShow;
        public static string LensSaid = "";
        const int MapSide = 128;
        static readonly int idLensScene = Shader.PropertyToID("_UnderScene"), idLensMap = Shader.PropertyToID("_UnderMap"), idMapAt = Shader.PropertyToID("_OceanMapAt");

        /// <summary>
        /// Whether the camera's glass is at the water or under it, by where the camera is this frame; and the pass over the
        /// finished picture put on the camera or taken off it accordingly. (Not put on for good: it copies the whole picture.)
        /// What the pass does is written into it just before the camera draws (Lens), when where the camera stands is final.
        /// </summary>
        void LensWanted(Camera cam, CelestialBody body)
        {
            if (underShader == null) { LensOff(); return; }
            if (lensMaterial == null) lensMaterial = new Material(underShader) { name = "Natural Ocean: the lens in the water" };
            Vector3d eye = (Vector3d)cam.transform.position;
            float over = (float)body.GetAltitude(eye) - HeightAt(eye);
            // (the glass reaches some way below the camera's middle: as far as the near plane is wide, and a margin for the
            // water's slope and for the frame the camera has yet to move in)
            float reach = cam.nearClipPlane * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * Mathf.Max(1f, cam.aspect) * 1.6f + 0.25f;
            bool wanted = over < reach && Test != 5f;
            if (wanted && lensOn != cam)
            {
                LensOff();
                lensPass = new CommandBuffer { name = "Natural Ocean: the lens in the water" };
                // (After everything see-through is drawn and before anything is done to the finished picture. Put with the
                // picture's own effects (BeforeImageEffects), as it first was, it came after the ones already there: the
                // lens's effects had been done, light and colour were numbers for the screen, and the picture's fourth
                // number, by which the sea says how far off its underside is, had been written over.)
                cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, lensPass);
                lensOn = cam;
                // (the picture kept for mirroring is to be taken after this, as it was after the game's fog: taken off here, it is put on again behind)
                MirrorOff();
            }
            else if (!wanted) LensOff();
            LensOn = lensOn != null;
        }

        void LensOff()
        {
            if (lensOn != null && lensPass != null) lensOn.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, lensPass);
            if (lensPass != null) { lensPass.Release(); lensPass = null; }
            lensOn = null; LensOn = false;
        }

        /// <summary>
        /// Just before the camera draws: where the water's surface cuts its glass, and the pass written out for this frame.
        /// The cut is the sea's as it is DRAWN: the innermost ring of its mesh is drawn once more, seen from straight above
        /// and no wider than the glass, into a small picture of the water's height there (the sea's own shader does it when
        /// told where the glass is: ocean.glsl), and the pass reads the water's edge on the glass from that. The waves'
        /// numbers at the camera, which is what the line went by at first, are a finger's breadth off the mesh, and gave a
        /// band along the line with the wrong picture in it; they are still handed over, for wherever the map has nothing.
        /// </summary>
        void Lens(Camera cam, CelestialBody body, Vector3d eye, float over, Vector3 up)
        {
            Transform t = cam.transform;
            float near = cam.nearClipPlane, tanUp = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad), tanAcross = tanUp * cam.aspect;
            // ---- the pass for this frame
            float half = 1.1f * near * Mathf.Sqrt(tanAcross * tanAcross + tanUp * tanUp) + 0.01f;
            // (the map only while the surface can be across the glass: deeper down the glass is all wet, and the water taken as flat says so)
            bool mapped = surface != null && surface.Showing && Mapped > 0.5f && over > -(2f * half + 0.5f);
            lensPass.Clear();
            if (mapped)
            {
                Vector3 glass = t.position + t.forward * near;
                if (lensBlock == null) lensBlock = new MaterialPropertyBlock();
                lensBlock.SetVector(idMapAt, new Vector4(glass.x, glass.y, glass.z, 1f / half));
                lensPass.GetTemporaryRT(idLensMap, MapSide, MapSide, 16, FilterMode.Bilinear, SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat) ? RenderTextureFormat.ARGBFloat : RenderTextureFormat.ARGBHalf);
                lensPass.SetRenderTarget(idLensMap);
                lensPass.ClearRenderTarget(true, true, Color.clear);
                lensPass.DrawMesh(surface.Inner, surface.InnerAt, surface.Material, 0, 0, lensBlock);
#if DEV
                // (for MapTest: the same map once more into a picture that is kept, with where and how large it was)
                if (mapKept != null)
                {
                    lensPass.SetRenderTarget(mapKept);
                    lensPass.ClearRenderTarget(true, true, Color.clear);
                    lensPass.DrawMesh(surface.Inner, surface.InnerAt, surface.Material, 0, 0, lensBlock);
                    mapGlass = glass; mapHalf = half; mapFrame = Time.frameCount;
                }
#endif
            }
            lensPass.GetTemporaryRT(idLensScene, -1, -1, 0, FilterMode.Bilinear, RenderTextureFormat.DefaultHDR);
            lensPass.Blit(BuiltinRenderTextureType.CameraTarget, idLensScene);
            lensPass.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            lensPass.DrawMesh(Foam.Sheet, Matrix4x4.identity, lensMaterial, 0, 0);
            lensPass.ReleaseTemporaryRT(idLensScene);
            if (mapped) lensPass.ReleaseTemporaryRT(idLensMap);

            // ---- the water at the camera taken as flat (for where the map has nothing): its height there and its slope, a hand to either side along two level ways
            Vector3 a = Vector3.Cross(up, t.forward);
            if (a.sqrMagnitude < 1e-4f) a = Vector3.Cross(up, t.up);
            a.Normalize();
            Vector3 b = Vector3.Cross(up, a);
            const float Step = 0.2f;
            float da = (HeightAt(eye + (Vector3d)a * Step) - HeightAt(eye - (Vector3d)a * Step)) / (2f * Step);
            float db = (HeightAt(eye + (Vector3d)b * Step) - HeightAt(eye - (Vector3d)b * Step)) / (2f * Step);
            Vector3 normal = (up - a * Mathf.Clamp(da, -1.5f, 1.5f) - b * Mathf.Clamp(db, -1.5f, 1.5f)).normalized;
            lensMaterial.SetVector("_UnderLens", new Vector4(tanAcross, tanUp, near, (float)(clock % 1024.0)));
            lensMaterial.SetVector("_UnderPlane", new Vector4(Vector3.Dot(t.right, normal), Vector3.Dot(t.up, normal), Vector3.Dot(t.forward, normal), over * Vector3.Dot(normal, up)));
            // (the map's heights are along the sea's own up, as its mesh was laid: the two level axes crossed)
            Vector3 upSea = mapped ? Vector3.Cross(lensSecond, lensFirst).normalized : up;
            lensMaterial.SetVector("_UnderUp", new Vector4(Vector3.Dot(t.right, upSea), Vector3.Dot(t.up, upSea), Vector3.Dot(t.forward, upSea), mapped ? 1f : 0f));
            lensMaterial.SetVector("_UnderMapA", new Vector4(Vector3.Dot(t.right, lensFirst) / half, Vector3.Dot(t.up, lensFirst) / half, Vector3.Dot(t.forward, lensFirst) / half, half));
            lensMaterial.SetVector("_UnderMapB", new Vector4(Vector3.Dot(t.right, lensSecond), Vector3.Dot(t.up, lensSecond), Vector3.Dot(t.forward, lensSecond), 0f) / half);
            // ---- the sun's light gathered by the waves (the lines of light on things under water, and the shafts): the waves
            // themselves, where the camera is among them, and which way the sun's light goes in water
            Vector3 fromMid = t.position - lensMid;
            lensMaterial.SetVector("_UnderEye", new Vector4(Vector3.Dot(fromMid, lensFirst), Vector3.Dot(fromMid, lensSecond), 0f, 0f));
            Vector3 level = lensToSun - upSea * Vector3.Dot(lensToSun, upSea);
            Vector3 inWater = level / 1.333f;
            float rise = Mathf.Sqrt(Mathf.Max(1f - inWater.sqrMagnitude, 0.01f));
            lensMaterial.SetVector("_UnderSun", new Vector4(Vector3.Dot(inWater, lensFirst) / rise, Vector3.Dot(inWater, lensSecond) / rise, Vector3.Dot(lensToSun, upSea) > 0.02f ? lensSunny * Rays : 0f, 0f));
            lensMaterial.SetVector("_OceanLay", new Vector4(1f / Waves.Longest, Waves.Ratio, Waves.Size, Waves.Large));
            lensMaterial.SetVector("_OceanTwin", new Vector4(Waves.TwinSize, Waves.TwinCos, Waves.TwinSin, Waves.TwinWeight));
            Vector3 sunWay = (inWater + upSea * rise).normalized;
            lensMaterial.SetVector("_UnderSunWay", new Vector4(Vector3.Dot(t.right, sunWay), Vector3.Dot(t.up, sunWay), Vector3.Dot(t.forward, sunWay), 0f));
            lensMaterial.SetVector("_OceanAt3", lensAts[0]); lensMaterial.SetVector("_OceanAt4", lensAts[1]); lensMaterial.SetVector("_OceanAt5", lensAts[2]); lensMaterial.SetVector("_OceanAt6", lensAts[3]);
            if (waves != null) lensMaterial.SetTexture("_OceanSlope", waves.Slope);
            // (the water's light dims with how deep the camera is: by e in some twenty-five metres of clear water)
            float deep = Mathf.Max(-over, 0f);
            Color light = lensLight * Mathf.Exp(-deep / (0.85f * Mathf.Max(lensSees, 3f)));
            lensMaterial.SetVector("_UnderLight", new Vector4(light.r, light.g, light.b, QualitySettings.activeColorSpace == ColorSpace.Gamma ? 1f : 0f));
            lensMaterial.SetVector("_UnderSky", new Vector4(lensSky.r, lensSky.g, lensSky.b, LensShow));
#if DEV
            LensSaid = "The lens: the camera's picture " + (cam.allowHDR ? "keeps light as it is (HDR)" : "is kept as numbers for the screen") + (cam.activeTexture != null ? ", drawn into " + cam.activeTexture.format + " " + cam.activeTexture.width + "x" + cam.activeTexture.height + " x" + cam.activeTexture.antiAliasing : ", drawn straight to the screen") + (cam.allowMSAA ? ", smoothed edges allowed (" + QualitySettings.antiAliasing + ")" : "") + "; the map " + (mapped ? "drawn, half a side " + half.ToString("F3") + " m" : "not drawn") + "; the camera " + over.ToString("F3") + " m over the water; the ground under it " + (seabed != null ? seabed.At(at.x, at.y).ToString("F1") : "unknown") + " m against the sea's level; the water's light " + lensLight.r.ToString("F3") + " " + lensLight.g.ToString("F3") + " " + lensLight.b.ToString("F3") + ".";
#endif
            // (What a metre of water takes of each colour: red by far the most, gone in a few metres. Set so that at as far as
            // one sees the blue is down to a sixth.)
            float sees = Mathf.Max(lensSees, 3f);
            lensMaterial.SetVector("_UnderTakes", new Vector4(9f / sees, 2.4f / sees, 1.8f / sees, Climbs));
        }

        static void SeenWith(Camera cam)
        {
            Sea s = instance;
            if (s == null || cam != s.mirrorOn) return;
            // (kept as the camera draws: at the next frame it is the last picture's)
            s.seenBefore = s.seenWith; s.seenOnce = s.seenWith != Matrix4x4.zero;
            s.seenWith = cam.projectionMatrix * cam.worldToCameraMatrix;
        }

        // (others false: whatever other seas there are stay away)
        void Off(string said, bool others = true)
        {
            Report = said;
            SeaSound.Quiet();
            if (surface != null) surface.Hide();
            foreach (var pair in grabs) if (pair.Key != null) pair.Key.RemoveCommandBuffer(CameraEvent.AfterForwardOpaque, pair.Value);
            foreach (var pair in grabs) pair.Value.Release();
            grabs.Clear();
            FarDepthOff();
            MirrorOff();
            LensOff();
            for (int n = 0; n < stockUnder.Length; n++) if (stockUnder[n] != null) stockUnder[n].fxOn = true;
            if (others) OtherSeas.Back();
        }

        static CelestialBody fadesOf;
        static double goesFrom, goneFrom, restFrom;
        /// <summary>
        /// (0.4.4) How much of this sea is to be seen from a height, 0 to 1. From high up the game lets a world's ground go over to the picture
        /// of the whole planet, which has the sea painted on it: on Kerbin from 100 to 120 km, on Eve from 60 to 110, on Laythe from 40 to 110.
        /// This sea goes over with it. Until 0.4.3 it was cut off at 60 km, and the sea changed its colour and the sun's path on it from one
        /// frame to the next. "over": so high that the ground is put away altogether, and with it every sea.
        /// </summary>
        static float ShownFrom(CelestialBody body, double high, out bool over)
        {
            if (fadesOf != body)
            {
                fadesOf = body; goesFrom = 50000.0; goneFrom = 60000.0; restFrom = 60000.0;
                try
                {
                    foreach (PQSMod_CelestialBodyTransform t in body.pqsController.GetComponentsInChildren<PQSMod_CelestialBodyTransform>(true))
                    {
                        if (t.planetFade == null || t.planetFade.fadeEnd <= t.planetFade.fadeStart || t.planetFade.fadeEnd < 1000f) continue;
                        goesFrom = t.planetFade.fadeStart; goneFrom = t.planetFade.fadeEnd; restFrom = Math.Max(goneFrom, t.deactivateAltitude);
                        break;
                    }
                }
                catch (Exception) { }
            }
            over = high >= restFrom;
            return Mathf.Clamp01((float)((goneFrom - high) / (goneFrom - goesFrom)));
        }

        void OnDestroy()
        {
            Off("");
            Camera.onPreCull -= SeenWith;
            Camera.onPreRender -= UnderByWaves;
            GameEvents.onCrashSplashdown.Remove(Crashed);
            if (mirror != null) { mirror.Release(); Destroy(mirror); }
            if (mirrorGrab != null) mirrorGrab.Release();
            if (waves != null) waves.Dispose();
            if (surface != null) surface.Dispose();
            if (foam != null) foam.Dispose();
            if (seabed != null) seabed.Dispose();
            if (spray != null) spray.Dispose();
            if (weed != null) weed.Dispose();
            SeaSound.Drop();
            if (instance == this) instance = null;
        }

        static Camera Find(string name)
        {
            Camera named = Keystone.Names.CameraNamed(name, false); if (named != null) return named;
            return null;
        }

        // (Development: where LateUpdate's time goes, part by part: Sea.Parts. Begin and Mark are left out of a release build.)
        [System.Diagnostics.Conditional("DEV")] static void Begin()
        {
#if DEV
            partsWatch.Reset(); partsWatch.Start(); partsLast = 0.0; partsFrames++;
#endif
        }
        [System.Diagnostics.Conditional("DEV")] static void Mark(string name)
        {
#if DEV
            double now = partsWatch.Elapsed.TotalMilliseconds, d = now - partsLast; partsLast = now;
            if (!partsSum.ContainsKey(name)) { partsSum[name] = 0.0; partsWorst[name] = 0.0; partsOrder.Add(name); }
            partsSum[name] += d; if (d > partsWorst[name]) { partsWorst[name] = d; partsWhen[name] = Time.realtimeSinceStartup; }
#endif
        }
#if DEV
        static readonly System.Diagnostics.Stopwatch partsWatch = new System.Diagnostics.Stopwatch();
        static readonly Dictionary<string, double> partsSum = new Dictionary<string, double>(), partsWorst = new Dictionary<string, double>();
        static readonly Dictionary<string, float> partsWhen = new Dictionary<string, float>();
        static readonly List<string> partsOrder = new List<string>();
        static int partsFrames; static double partsLast;
        public static string Parts()
        {
            var b = new System.Text.StringBuilder("LateUpdate over " + partsFrames + " frames, ms (mean, worst):");
            foreach (string n in partsOrder) b.Append(" | ").Append(n).Append(' ').Append((partsSum[n] / Math.Max(1, partsFrames)).ToString("F3")).Append(", ").Append(partsWorst[n].ToString("F2"))
                .Append(partsWhen.TryGetValue(n, out float when) ? " at " + when.ToString("F0") : "");
            b.Append(" | (now " + Time.realtimeSinceStartup.ToString("F0") + ")");
            partsFrames = 0; partsSum.Clear(); partsWorst.Clear(); partsWhen.Clear(); partsOrder.Clear();
            return b.ToString();
        }
#endif

        float reportAt = -10f;

        void LateUpdate()
        {
            Ocean.Tell(Drawn);
#if DEV
            double costFrom = SeaCosts.Now;
            try { Frame(); } finally { SeaCosts.Add("the sea's LateUpdate", costFrom); }
        }

        void Frame()
        {
#else
            Frame();
        }

        void Frame()
        {
#endif
            if (Ocean.On == null || !Ocean.On) { Off(""); return; }
            if (!tried) Load();
            if (shader == null) { Off("Natural Ocean: " + why); return; }
            CelestialBody body = FlightGlobals.currentMainBody;
            Camera near = Find("Camera 00"), far = Find("Camera 01") ?? near;
            if (body == null || !body.ocean || near == null || MapView.MapIsEnabled) { Off(body != null && !body.ocean ? "No sea on " + body.bodyName + "." : ""); return; }
            double R = body.Radius;
            Vector3d camFrom = (Vector3d)near.transform.position - body.position;
            double high = camFrom.magnitude - R;
            // (from far above, the game's picture of the whole planet has the sea)
            float shown = ShownFrom(body, high, out bool over);
            if (shown <= 0.002f)
            {
                Off("Too high for the sea to be drawn in waves.", over);
                // (between the two, where the ground is still kept but no longer seen, no other sea is let in for some kilometres)
                if (!over && (Ocean.Others == null || Ocean.Others)) OtherSeas.Away(body);
                return;
            }
            if (waves == null) waves = new Waves();
            Ocean.Give(waves);
            if (surface == null) surface = new Surface(shader);
            surface.Shown = shown;
            if (foam == null) foam = new Foam(foamShader);
            if (seabed == null) seabed = new Seabed();

            Begin();
            // ---- the planet's own axes in the scene, and the sea's two axes carried along
            Vector3d fx = body.GetSurfaceNVector(0.0, 0.0), fy = body.GetSurfaceNVector(0.0, 90.0), fz = body.GetSurfaceNVector(90.0, 0.0);
            Vector3d upScene = camFrom.normalized;
            Vector3d up = new Vector3d(Vector3d.Dot(upScene, fx), Vector3d.Dot(upScene, fy), Vector3d.Dot(upScene, fz));
            if (placedOn != body.bodyName || Vector3d.Dot(up, upWas) < 0.999)
            {
                // (begun afresh: the first axis east)
                firstFixed = Vector3d.Cross(new Vector3d(0, 0, 1), up);
                if (firstFixed.sqrMagnitude < 1e-6) firstFixed = Vector3d.Cross(new Vector3d(0, 1, 0), up);
                firstFixed = firstFixed.normalized;
                placedOn = body.bodyName; upWas = up;
                at = new Vector2d(0.0, 0.0);
                // (and what is kept on the sea's two axes begun again with them: the seabed's maps and the white water's. Their
                // points are numbered from where the axes begin, and those begin again at the camera's new place; kept, each map
                // went on holding the ground, or the foam, of where the camera had been, drawn round where it is now: the space
                // centre's coast as a pale slab 30 km out to sea, with a straight edge where the coarsest map ended, seen straight
                // down from 8-50 km after the camera had been taken there (the main chat, 2026-10-20). Shown that far out since the
                // water's depth there has been read from the maps (07114f1).)
                seabed.Forget(); foam.Forget();
#if DEV
                traceForgot = true;
#endif
            }
            Vector3d first = (fx * firstFixed.x + fy * firstFixed.y + fz * firstFixed.z).normalized;
            Vector3d second = Vector3d.Cross(first, upScene).normalized;
            Vector3d secondFixed = new Vector3d(Vector3d.Dot(second, fx), Vector3d.Dot(second, fy), Vector3d.Dot(second, fz));
            Vector3d gone = (up - upWas) * R;
            at += new Vector2d(Vector3d.Dot(gone, firstFixed), Vector3d.Dot(gone, secondFixed));
            upWas = up;
            firstFixed = (firstFixed - up * Vector3d.Dot(firstFixed, up)).normalized;
            first = (fx * firstFixed.x + fy * firstFixed.y + fz * firstFixed.z).normalized;
            second = Vector3d.Cross(first, upScene).normalized;

            // ---- the sea's clock: the game's, but never faster than four times real time (a sea at a thousand times is a flicker)
            double ut = Planetarium.GetUniversalTime();
            if (!double.IsNaN(utWas)) clock += Math.Max(0.0, Math.Min(ut - utWas, 4.0 * Time.unscaledDeltaTime + 0.02));
            utWas = ut;

            Mark("axes");
            // ---- what the sea is doing: the wind the weather has here, eased (a sea is always behind its wind)
            Vector3d eastScene = Vector3d.Cross(upScene, fz).normalized, northScene = Vector3d.Cross(eastScene, upScene).normalized;
            body.GetLatLonAlt((Vector3d)near.transform.position, out double lat, out double lon, out double _);
            WeatherHere weatherHere = Keystone.Weather.There ? Keystone.Weather.At(body, lat, lon, ut) : default(WeatherHere);
            Vector3d windEN = Keystone.Weather.There ? weatherHere.Wind : new Vector3d(-4.5, -1.0, 0.0);
            // (the rain on the sea: water, not snow; eased over some seconds, as a shower comes and goes)
            float rainWanted = Keystone.Weather.There ? weatherHere.Rain * Mathf.Clamp01(1f - weatherHere.Snow - weatherHere.Pellets) : 0f;
            rainOnSea = Mathf.MoveTowards(rainOnSea, rainWanted, Time.deltaTime * 0.1f);
            Vector3d windScene = eastScene * windEN.x + northScene * windEN.y;
            float rough = Ocean.Rough != null ? (float)Ocean.Rough : 1f;
            float speed = (float)Math.Sqrt(windEN.x * windEN.x + windEN.y * windEN.y) * rough;
            float to = (float)Math.Atan2(Vector3d.Dot(windScene, second), Vector3d.Dot(windScene, first));
#if DEV
            if (heldWind >= 0f) speed = heldWind;
            if (!float.IsNaN(heldTo)) to = heldTo;
#endif
            // (a swell from elsewhere, by where on the planet and which day, from its own way)
            uint day = unchecked((uint)(long)Math.Floor(ut / 21600.0)), place = unchecked((uint)(long)(Math.Floor(lat / 20.0) * 31 + Math.Floor(lon / 20.0)));
            float chance = Hash(day * 7919u + place * 104729u), chance2 = Hash(day * 31337u + place * 7u + 5u);
            // (the open sea is hardly ever without swell: the wind of storms a thousand kilometres off arrives as long, smooth
            // waves, a metre or two high, eleven to fifteen seconds apart; flat only in sheltered water)
            float swell = Mathf.Lerp(0.7f, 2.2f, chance) * Mathf.Clamp01(rough), swellPeriod = Mathf.Lerp(10f, 15f, chance2), swellTo = chance2 * 6.2832f + 1.3f;
#if DEV
            if (heldSwell >= 0f) swell = heldSwell;
            // (the swell made to run so many degrees across the wind's waves: a cross sea)
            if (!float.IsNaN(heldCross)) swellTo = to + heldCross * Mathf.Deg2Rad;
#endif
            var wanted = new SeaState
            {
                // (every patch is laid twice, the second time turned: the waves of the two run half that turn to either side of the way asked for)
                Wind = speed, WindTo = to + 0.5f * Waves.TwinTurn, Fetch = Reach, Depth = 0f, Swell = swell, SwellPeriod = swellPeriod, SwellTo = swellTo + 0.5f * Waves.TwinTurn,
                Gravity = (float)(body.GeeASL * 9.80665), Air = AirOver(body)
            };
            if (!seaSet) { sea = wanted; seaSet = true; }
            else
            {
                // (the wind sea rises over ten minutes and dies over half an hour; the swell changes with the day)
                // (and the thicker the air, the faster a wind raises its sea: the stress it puts on the water goes as the air's
                // density, and a sea grows by what it is given. Eve's in a couple of minutes, Laythe's a little slower than here.)
                float hold = Mathf.Clamp(wanted.Air > 0f ? wanted.Air : 1f, 0.2f, 6f);
                float step = (float)Math.Min(1.0, Math.Max(0.0, Time.deltaTime * (wanted.Wind > sea.Wind ? hold / 600.0 : 1.0 / 1800.0) * 3.0));
#if DEV
                if (heldWind >= 0f) step = Mathf.Min(1f, Time.unscaledDeltaTime * 0.7f);
#endif
                sea.Wind = Mathf.Lerp(sea.Wind, wanted.Wind, step);
                sea.WindTo = Mathf.LerpAngle(sea.WindTo * Mathf.Rad2Deg, wanted.WindTo * Mathf.Rad2Deg, Mathf.Max(step, 0.01f)) * Mathf.Deg2Rad;
                sea.Swell = Mathf.Lerp(sea.Swell, wanted.Swell, step); sea.SwellPeriod = Mathf.Lerp(sea.SwellPeriod, wanted.SwellPeriod, step);
                sea.SwellTo = wanted.SwellTo; sea.Fetch = wanted.Fetch; sea.Depth = wanted.Depth; sea.Gravity = wanted.Gravity; sea.Air = wanted.Air;
            }
            waves.Sea = sea;
            Mark("weather");
            waves.Step(clock, Mathf.Min(Time.unscaledDeltaTime, 0.1f));

            Mark("waves");
            // ---- the mesh: finer the nearer the camera is to the water, out to the horizon
            float above = (float)Math.Max(high, 1.0);
            // (With the camera at the water itself, four times finer still: the water's surface then crosses the glass, and
            // where it cuts it is drawn as a line across the whole picture. On cells of a hand's breadth that line was three
            // or four straight strokes with corners between; on these it is a curve, and carries the ripples.)
            float overWater = (float)high - HeightAt((Vector3d)near.transform.position);
            fineAtGlass = overWater < (fineAtGlass ? 2.5f : 1.5f) && overWater > (fineAtGlass ? -3f : -2f);
            float cell = Mathf.Clamp(Mathf.Pow(2f, Mathf.Round(Mathf.Log(above * 0.004f, 2f))), fineAtGlass ? 0.03125f : 0.125f, 64f);
            double horizon = Math.Sqrt(2.0 * R * above + (double)above * above) + 2000.0;
            int rings = Mathf.Clamp(Mathf.CeilToInt(Mathf.Log((float)horizon / (cell * Surface.Cells * 0.5f), 2f)) + 1, 4, Surface.Rings);
            Vector3 mid = (Vector3)(body.position + upScene * R);
            float reach = surface.Lay(mid, (Vector3)first, (Vector3)upScene, (Vector3)second, at, cell, rings);
            Material m = surface.Material;
            m.SetVector("_OceanMid", new Vector4(mid.x, mid.y, mid.z, (float)R));
            m.SetVector("_OceanAxisA", new Vector4((float)first.x, (float)first.y, (float)first.z, Surface.Cells * 0.5f));
            lensFirst = (Vector3)first; lensSecond = (Vector3)second; lensMid = mid;
            // (nought but for the lens's one drawing of the innermost ring from above: Lens)
            m.SetVector(idMapAt, Vector4.zero);
            m.SetVector("_OceanAxisB", new Vector4((float)second.x, (float)second.y, (float)second.z, Mathf.Max(1f, (float)(horizon * 1.6) / reach)));
            m.SetVector("_OceanLay", new Vector4(1f / Waves.Longest, Waves.Ratio, Waves.Size, Waves.Large));
            m.SetVector("_OceanTwin", new Vector4(Waves.TwinSize, Waves.TwinCos, Waves.TwinSin, Waves.TwinWeight));
            for (int n = 0; n < Waves.Patches; n++)
            {
                // (where the point under the camera is in each patch as first laid, and as laid the second time: smaller and turned)
                double side = Waves.Sides[n], twin = side * Waves.TwinSize;
                Vector2 shift = Waves.TwinShift(n);
                var where = new Vector4(Part(at.x, side), Part(at.y, side),
                    Part((Waves.TwinCos * at.x - Waves.TwinSin * at.y) / twin + shift.x, 1.0), Part((Waves.TwinSin * at.x + Waves.TwinCos * at.y) / twin + shift.y, 1.0));
                m.SetVector(IdAt[n], where);
                if (n >= 3 && n < 7) lensAts[n - 3] = where;
            }
            // (z: the lens's own pass lays the water between the camera and things under it: the sea's own shader then leaves that out)
            m.SetVector("_OceanShore", new Vector4(1f, Test >= 10f ? Test - 10f : 0f, underShader != null && Test != 5f ? 1f : 0f, LensOn ? 1f : 0f));
            m.SetVector("_OceanAtSpot", new Vector4((float)(at.x - Math.Floor(at.x / 1024.0) * 1024.0), (float)(at.y - Math.Floor(at.y / 1024.0) * 1024.0), 0f, 0f));
            m.SetVector("_OceanRoughA", new Vector4(waves.Patch[0].Roughness, waves.Patch[1].Roughness, waves.Patch[2].Roughness, waves.Patch[3].Roughness));
            m.SetVector("_OceanRoughB", new Vector4(waves.Patch[4].Roughness, waves.Patch[5].Roughness, waves.Patch[6].Roughness, waves.Patch[7].Roughness));
            m.SetTexture("_OceanMoved", waves.Moved); m.SetTexture("_OceanSlope", waves.Slope);
            // (a blow's dent in the water, and the next one expected: Dents)
            if (dents == null) dents = new Dents();
            Dents.Predict();
#if DEV
            double dentFrom = SeaCosts.Now;
#endif
            dents.Step(body, at, m, foam != null ? foam.Work : null);
#if DEV
            SeaCosts.Add("the dent (Dents.Step)", dentFrom);
#endif
            // (and the waves a hull makes going through the water: Wakes)
            if (wakes == null) wakes = new Wakes();
            wakes.Step(body, at, m);

            Mark("mesh, dents");
            // ---- the ground under the sea, for the shallows; and how high each patch's waves are, for what the depth lets through
            seabed.Step(body, at, body.position + upScene * R, first, second, upScene, m, foam.Work);
#if DEV
            if (traceLeft > 0)
            {
                traceLeft--;
                traceSaid.Append(Time.frameCount).Append(' ').Append(Time.realtimeSinceStartup.ToString("F3")).Append(" high ").Append(high.ToString("F0"))
                         .Append(" at ").Append(at.x.ToString("F0")).Append(',').Append(at.y.ToString("F0")).Append(traceForgot ? " BEGUN AFRESH" : "")
                         .Append(" | near ").Append(near.nearClipPlane.ToString("F1")).Append('-').Append(near.farClipPlane.ToString("F0"))
                         .Append(" far ").Append(far.nearClipPlane.ToString("F0")).Append('-').Append(far.farClipPlane.ToString("F0"))
                         .Append(" cell ").Append(cell.ToString("F0")).Append(" rings ").Append(rings).Append(" | last cut").Append(Surface.CutSaid)
                         .Append(" | ").Append(seabed.Says()).Append('\n');
            }
            traceForgot = false;
            if (traceLeft == 0) Surface.Tracing = false;
#endif
            var highA =new Vector4(waves.Patch[0].Height, waves.Patch[1].Height, waves.Patch[2].Height, waves.Patch[3].Height);
            var highB = new Vector4(waves.Patch[4].Height, waves.Patch[5].Height, waves.Patch[6].Height, waves.Patch[7].Height);
            m.SetVector("_OceanHighA", highA); m.SetVector("_OceanHighB", highB);
            foam.Work.SetVector("_OceanHighA", highA); foam.Work.SetVector("_OceanHighB", highB);
            // (The surf's two trains: the swell's and the wind sea's dominant waves, as high as they are out at sea. Each train's
            // count of periods is kept in two parts, the whole periods gone and the part of one: together they would be too
            // long a number for the graphics card to keep the part exactly.)
            double swellEvery = Math.Max(sea.SwellPeriod, 2f), windEvery = Math.Max(2.0 * Math.PI / Math.Max(Spectrum.Peak(sea), 0.05), 1.5);
            double swellCount = waves.ShownTime / swellEvery, windCount = waves.ShownTime / windEvery;
            var surfA = new Vector4((float)swellEvery, sea.Swell * 0.9f, (float)windEvery, (float)Spectrum.WindHeight(sea) * 0.6f);
            var surfB = new Vector4((float)(swellCount - Math.Floor(swellCount)), (float)(Math.Floor(swellCount) % 4096.0), (float)(windCount - Math.Floor(windCount)), (float)(Math.Floor(windCount) % 4096.0));
            var pinned = new Vector4((float)(at.x - Math.Floor(at.x / 1024.0) * 1024.0), (float)(at.y - Math.Floor(at.y / 1024.0) * 1024.0), 0f, 0f);
            m.SetVector("_OceanSurfA", surfA); m.SetVector("_OceanSurfB", surfB);
            foam.Work.SetVector("_OceanSurfA", surfA); foam.Work.SetVector("_OceanSurfB", surfB); foam.Work.SetVector("_OceanAtSpot", pinned);

            Mark("seabed");
            // ---- the white water, remembered from moment to moment (whitecaps: none below three metres a second, as the wind has it from six)
            float ready = Mathf.Clamp01((sea.Wind - 3f) / 3f);
            if (!float.IsNaN(waves.Breaks))
            {
#if DEV
                // (for SeenTest: white water laid at a known place, as a hull would churn it)
                if (Time.unscaledTime < seenMarkUntil) Foam.Mark(new Vector2d(at.x + seenMark.x, at.y + seenMark.y), 5f, 1f);
#endif
                foam.Step(waves, at, above, double.IsNaN(foamClock) ? 0.0 : Math.Max(0.0, Math.Min(waves.ShownTime - foamClock, 1.0)), ready, sea.WindTo - 0.5f * Waves.TwinTurn, sea.Wind, sea.Gravity, m);
                foamClock = waves.ShownTime;
            }

            Mark("white water");
            // ---- the light: the sun as the game has it, the sky by how high the sun stands, both as the weather leaves them
            Vector3d toSun = Planetarium.fetch != null && Planetarium.fetch.Sun != null ? ((Vector3d)Planetarium.fetch.Sun.position - (Vector3d)near.transform.position).normalized : upScene;
            float sunUp = (float)Vector3d.Dot(toSun, upScene);
            // (the game's own haze, Scatterer's: the sea takes it as the land beside it does; ocean.glsl, airAlong)
            Keystone.WorldAir air = Keystone.WorldAir.Of(body);
            if (!(HazeAsLand && air.Scatterers && air.Hand(m, R, 1f))) m.SetVector("_AirShown", Vector4.zero);
            m.SetVector("_OceanAirSun", new Vector4((float)toSun.x, (float)toSun.y, (float)toSun.z, 0f));
            Light sunLight = Sun.Instance != null ? Sun.Instance.sunLight : null;
            Color sunTint = sunLight != null ? sunLight.color * Mathf.Min(sunLight.intensity, 1.5f) : Color.white;
            // (and as the air leaves it, against how it leaves the sun's light from overhead: the game's light is the sun's above the
            // air, and Scatterer reddens it for the land by itself. Until then the sun's path on the sea at sunset was cold white
            // between golden clouds.)
            if (HazeAsLand && air.Scatterers && air.Ready)
            {
                Color here = air.Through(0f, sunUp), overhead = air.Through(0f, 1f);
                sunTint = new Color(sunTint.r * here.r / Mathf.Max(overhead.r, 0.01f), sunTint.g * here.g / Mathf.Max(overhead.g, 0.01f), sunTint.b * here.b / Mathf.Max(overhead.b, 0.01f), 1f);
            }
            float daylight = Mathf.Clamp01(sunUp * 5f + 0.15f), dusk = Mathf.Clamp01(1f - sunUp * 4f);
            WeatherShade shade = Keystone.Weather.There ? Keystone.Weather.Shade(body, (Vector3d)near.transform.position, toSun, ut) : new WeatherShade { Sun = 1f, Sky = 1f, Grey = 0f };
            Color top = new Color(0.035f, 0.11f, 0.32f) * daylight, low = Color.Lerp(new Color(0.36f, 0.50f, 0.68f), new Color(0.62f, 0.42f, 0.30f), dusk * 0.7f) * daylight;
            // (an overcast sky is brightest overhead: about three times as bright as at the horizon (the CIE's overcast sky,
            // (1 + 2 sin h) / 3); a clear one the other way round. As it first was, the grey overhead was half the grey at the
            // horizon, and an overcast sea came out darker and bluer than one is)
            // (Under rain and under a dark deck the sky the sea mirrors is flat, and a little under the horizon's grey (2026-11-11).
            // The CIE's overcast, 2.6 times as bright overhead, is a thin bright overcast's. The deck Natural Weather draws over
            // rain, seen through the rain's veil, is as dark overhead as at the horizon, and mirroring the brighter sky the sea
            // stood at 0.81 to 0.85 of the sky's brightness in the picture, its middle distance as bright as the sky, its far
            // water brighter and its foam up to four times as bright, which water lit by that sky cannot be (the owner, of a sea
            // in rain: "Shouldn't the ocean be darker when it's rainy and cloudy?"; real water sends back a tenth to a quarter of
            // the sky's light looking down, and never more than the sky). How flat: all of it in rain from a third of a cloudburst,
            // or where the sky's light is under a third of a clear day's.)
            float flat = shade.Grey * Mathf.Clamp01(Mathf.Max(rainOnSea * 3f, (0.8f - shade.Sky) / 0.5f));
            float greyLow = low.grayscale * 0.85f * Mathf.Lerp(1f, FlatLow, flat), greyTop = greyLow * Mathf.Lerp(2.6f, FlatTop, flat);
            top = Color.Lerp(top, new Color(greyTop, greyTop, greyTop * 1.04f), shade.Grey) * shade.Sky;
            low = Color.Lerp(low, new Color(greyLow, greyLow, greyLow * 1.03f), shade.Grey) * shade.Sky;
            // (Since 2026-12-24: under a closed sky that the weather mod draws itself, the sky the sea mirrors is that one, as bright as it
            // is drawn (Keystone's Weather.CloudLight: the clouds' own light, six to thirty-five degrees up): a little less of it at the
            // horizon, a little more overhead. By the weather's number alone the sea mirrored a sky three to five times as bright as the
            // one over it, and its surf stood eight times as bright as the clouds.)
            if (Deck(out Color deck, out float covers))
            {
                float closed = Mathf.InverseLerp(0.7f, 0.95f, covers) * (1f - dusk * dusk * dusk);
                top = Color.Lerp(top, deck * 1.25f, closed); low = Color.Lerp(low, deck * 0.9f, closed);
            }
            // (and as far as Natural Light's eye is open for cloud in the light itself, in stops, where no film is at work there (its
            // FilmLook.LightEye, since 2026-11-11; nought with TUFX, without Natural Light or with an older one): it makes the
            // sky's light so much stronger, and the sea's own sky goes with it. Without this the sky over a sea in rain was lifted
            // and the sea under it left as dark as it was, a hard dark band below the horizon (the PC, 2026-11-11).)
            float dayEye = Mathf.Pow(2f, Mathf.Clamp(Shader.GetGlobalFloat(idDayEye), 0f, 4f));
            top *= dayEye; low *= dayEye;
            // (How much sun reaches the water. Where the weather draws its own clouds (SunDimmed) they dim the sun by laying
            // their shadow over the finished picture, which this sea is drawn after, and the game's light is left as it was:
            // so the sea takes the weather's own share. Where they do not, the light mod has dimmed the game's light already.
            // As it first was, the other way round: under a full overcast the sea was lit as by the open sun, a strong navy.)
            // (Where the weather hands over its clouds' shadow itself (Natural Weather: _WeatherShadowSun), the sea reads it at each
            // point of its surface, and the sun here is left undimmed: under a sky of broken cloud the sea was one shade all
            // over, the craft's, where its sunlit patches and its shadows lie side by side.)
            bool shadowEachPoint = Shader.GetGlobalVector(idWeatherShadowSun).w > 0.5f;
            float sunReaches = (shade.SunDimmed && !shadowEachPoint ? shade.Sun : 1f) * Mathf.Clamp01(sunUp * 12f + 0.2f);
            Mark("light");
            // ---- by night, the Mun. A moonlit sea has a path of light on it towards the Mun as a sunlit one has towards the sun, and the
            // water and its foam show grey in its light; without it the sea was black from dusk to dawn whatever was in the sky. Where
            // the light mod works out the light of other worlds (Natural Light's _NaturalLightWorld: the brightest of them, turned up for
            // the eye as it lights the craft), the sea is given that world in place of the sun whenever it is the brighter of the two:
            // its path, its light on the water and the foam, all by the sun's own reckoning (the shader is not told which it is; the
            // clouds' shadow, worked out for the sun, it reads only while the sun is up). Its light through the weather's clouds as the
            // sun's is, towards it; the sky the water mirrors, the blue of the day sky in so much less light, which moonlight is.
            Vector4 world = Shader.GetGlobalVector(idWorld);
            if (world.w > 0.5f)
            {
                Vector4 worldLight = Shader.GetGlobalVector(idWorldLight);
                var toWorld = new Vector3d(world.x, world.y, world.z);
                float worldUp = (float)Vector3d.Dot(toWorld, upScene);
                // (as it shows on a white thing facing it, as the sun's tint is: the light mod's own "Mun's light")
                var worldTint = new Color(Mathf.LinearToGammaSpace(Mathf.Max(worldLight.x, 0f) * 1.06f), Mathf.LinearToGammaSpace(Mathf.Max(worldLight.y, 0f) * 1.06f), Mathf.LinearToGammaSpace(Mathf.Max(worldLight.z, 0f) * 1.06f));
                float worldReaches = Mathf.Clamp01(worldUp * 12f + 0.2f) * (Keystone.Weather.There ? Mathf.Clamp01(Keystone.Weather.Shade(body, (Vector3d)near.transform.position, toWorld, ut).Sun) : 1f);
                float moonShows = worldTint.maxColorComponent * worldReaches, sunShows = sunTint.maxColorComponent * sunReaches;
                // (the moonlit sky: the day's blue, scaled from the sun's light, as light, to the world's)
                float share = Mathf.Max(worldLight.x, Mathf.Max(worldLight.y, worldLight.z)) / 1.5f * worldReaches;
                top += new Color(0.035f, 0.11f, 0.32f) * share; low += new Color(0.36f, 0.50f, 0.68f) * share;
                if (moonShows > sunShows)
                {
                    toSun = toWorld; sunTint = worldTint; sunReaches = worldReaches;
                    MoonNow = moonShows;
                }
                else MoonNow = 0f;
            }
            else MoonNow = 0f;
            m.SetVector("_OceanSun", new Vector4((float)toSun.x, (float)toSun.y, (float)toSun.z, sunReaches));
            m.SetVector("_OceanSunTint", new Vector4(sunTint.r, sunTint.g, sunTint.b, Mathf.Max(waves.HeightNow, 0.05f)));
            m.SetVector("_OceanSkyTop", new Vector4(top.r, top.g, top.b, shade.Grey));
            m.SetVector("_OceanRain", new Vector4(rainOnSea, (float)(waves.ShownTime % 600.0), 0f, 0f));
            // (the gusts' pattern carried down the wind at about the wind's speed; patchy most in a light breeze)
            float gustTo = sea.WindTo - 0.5f * Waves.TwinTurn;
            gustDrift += new Vector2(Mathf.Cos(gustTo), Mathf.Sin(gustTo)) * (0.8f * sea.Wind * Mathf.Min(Time.deltaTime, 0.1f));
            gustDrift = new Vector2(Mathf.Repeat(gustDrift.x, 1024f), Mathf.Repeat(gustDrift.y, 1024f));
            // (In a light air the wind comes and goes over the water; in a breeze it is a quarter more here and a quarter less there. Until
            // 0.4.4 the roughest patches of a 4 m/s sea were seven times as rough as its calmest, and it lay in blotches.)
            float patchy = sea.Wind < 0.3f ? 0f : 1f - 0.75f * Mathf.SmoothStep(0f, 1f, (sea.Wind - 1.5f) / 4f);
            // (slicks down the wind: from a breath of wind, most in a light breeze, gone by 8 m/s, when the wind and the breaking
            // mix the film they are made of away (ocean.glsl, the gusts))
            float slicks = Mathf.Clamp01((sea.Wind - 0.7f) / 1.3f) * Mathf.Clamp01((8f - sea.Wind) / 3f);
            if (Test == 7f) { patchy = 0f; slicks = 0f; }
            m.SetVector("_OceanGust", new Vector4(gustDrift.x, gustDrift.y, patchy, slicks));
            // (how far the sea can be seen along: in a gale the air over it is full of spray)
            // (from a gale on the air over the sea is full of spray: in a storm one sees two or three kilometres along it, in a hurricane less)
            float thick = Mathf.Clamp01((sea.Wind - 12f) / 16f);
            m.SetVector("_OceanSkyLow", new Vector4(low.r, low.g, low.b, Mathf.Lerp(90000f, 2200f, Mathf.Pow(thick, 0.7f))));
            // (the wind for the mesh: which way it blows on the sea's two axes, how hard, and how much of a storm it is: from a
            // near gale the breaking crests go over)
            float windWay = sea.WindTo - 0.5f * Waves.TwinTurn;
            m.SetVector("_OceanWind", new Vector4(Mathf.Cos(windWay), Mathf.Sin(windWay), sea.Wind, Mathf.Lerp(0.6f, 1f, Mathf.Clamp01((sea.Wind - 8f) / 14f)) * Curl));
            // (crests going over: where the white water has a size of wave breaking, the mesh throws a lip: the same levels)
            m.SetVector("_OceanBreaks", new Vector4(waves.Levels[1], waves.Levels[2], waves.Levels[3], waves.Levels[4]));
            m.SetVector("_OceanBreakHow", new Vector4(Foam.Eased, Waves.Longer, Foam.Soft, Lip));
            m.SetVector("_OceanPlunge", new Vector4(Plunge.x, Plunge.y, PlungeAlone, 0f));
            Mark("the Mun");
            // ---- spray off the breaking crests, lit as the foam is
#if DEV
            if (spray == null) { var made = System.Diagnostics.Stopwatch.StartNew(); spray = new Spray(); Spray.MadeMs = made.Elapsed.TotalMilliseconds; }
#else
            if (spray == null) spray = new Spray();
#endif
            Color whiteLight = sunTint * ((shade.SunDimmed ? shade.Sun : 1f) * Mathf.Clamp01(sunUp * 12f + 0.2f) * (0.3f + 0.6f * Mathf.Max(sunUp, 0f))) + (top + low) * 0.6f;
            whiteLight = new Color(Mathf.Pow(Mathf.Clamp01(whiteLight.r * 0.62f), 1f / 2.2f), Mathf.Pow(Mathf.Clamp01(whiteLight.g * 0.62f), 1f / 2.2f), Mathf.Pow(Mathf.Clamp01(whiteLight.b * 0.62f), 1f / 2.2f), 1f);
#if DEV
            int gcBefore = GC.CollectionCount(0), gcBefore2 = GC.CollectionCount(2); var stepWatch = System.Diagnostics.Stopwatch.StartNew();
#endif
            spray.Step(foam, waves, at, body.position + upScene * R, first, second, upScene, sea.Wind, sea.WindTo - 0.5f * Waves.TwinTurn, above, whiteLight, Mathf.Min(Time.deltaTime, 0.1f));
#if DEV
            double stepMs = stepWatch.Elapsed.TotalMilliseconds;
            if (stepMs > Spray.StepWorstMs) { Spray.StepWorstMs = stepMs; Spray.StepWorstGc = (GC.CollectionCount(0) - gcBefore) + " young, " + (GC.CollectionCount(2) - gcBefore2) + " full"; Spray.StepWorstFrame = Time.frameCount; }
#endif
            Mark("spray");
            // ---- seaweed: the beds as the sea's shader sees them from afar (by where on the planet), and the plants near the camera
            m.SetVector("_WeedUp", new Vector4((float)up.x, (float)up.y, (float)up.z, (float)R));
            // (weed grows where life is: the home world alone, so far as anyone knows; Laythe's and Eve's seas are bare. w: 1 where nothing grows)
            bool lifeless = body != FlightGlobals.GetHomeBody();
            m.SetVector("_WeedFirst", new Vector4((float)firstFixed.x, (float)firstFixed.y, (float)firstFixed.z, lifeless ? 1f : 0f));
            m.SetVector("_WeedSecond", new Vector4((float)secondFixed.x, (float)secondFixed.y, (float)secondFixed.z, 0f));
            if (weedShader != null && (Ocean.Weeds == null || Ocean.Weeds) && !lifeless)
            {
                if (weed == null) weed = new Weed(weedShader);
                Vector3d eye = (Vector3d)near.transform.position;
                bool under = high < HeightAt(eye);
                // (the water goes to and fro along the way the swell runs, further the higher the sea)
                Vector3 sway = (Vector3)(first * Math.Cos(sea.SwellTo) + second * Math.Sin(sea.SwellTo));
                float much = Mathf.Clamp(0.12f + 0.1f * waves.HeightNow, 0.1f, 0.5f);
                Color sunLight2 = sunTint * ((shade.SunDimmed ? shade.Sun : 1f) * Mathf.Clamp01(sunUp * 12f + 0.2f) * (0.35f + 0.65f * Mathf.Max(sunUp, 0f)));
                Color fogged = Shader.GetGlobalColor("_UnderwaterFogColor");
                fogged = new Color(Mathf.Pow(fogged.r, 2.2f), Mathf.Pow(fogged.g, 2.2f), Mathf.Pow(fogged.b, 2.2f)) * (0.35f + 0.9f * Mathf.Max(sunUp, 0f));
                if (mirror != null) Shader.SetGlobalTexture("_OceanMirror", mirror);
                // (with the lens's own pass the weed is not fogged twice)
                weed.Step(body, eye, (float)high, under && (underShader == null || Test == 5f), LensOn, sway, much, clock, sunLight2, top + low, fogged, m);
            }
            else if (weed != null) { weed.Dispose(); weed = null; }
            float clear = Ocean.Clear != null ? (float)Ocean.Clear : 1f;
            // (the water's own colour: a clear sea's deep blue; a sea stirred by a strong wind carries bubbles, and near a coast
            // silt, that grey and green it)
            float stirred = Mathf.Clamp01((sea.Wind - 5f) / 12f);
            Color own = Color.Lerp(new Color(0.004f, 0.030f, 0.062f), new Color(0.010f, 0.032f, 0.040f), stirred * 0.7f);
            own = Liquid(body, own);
            m.SetVector("_OceanWater", new Vector4(own.r, own.g, own.b, 12f * clear));
            Mark("seaweed");
            // ---- the lens in the water: the water's own light (the game's colour for this sea's water, lit by the sun as
            // high as it stands and by the sky) and how far one sees through it (thirty metres in clear coastal water)
            {
                Color water = Shader.GetGlobalColor("_UnderwaterFogColor");
                Color sunNow = sunTint * ((shade.SunDimmed ? shade.Sun : 1f) * Mathf.Clamp01(sunUp * 12f + 0.2f));
                // (Over a shallow bottom the water's light is not the deep's blue: the bottom sends the sun back up through it,
                // and over sand a few metres down it is the green-blue of a lagoon. By how deep the water is under the camera.)
                float deepHere = seabed != null ? Mathf.Max(-seabed.At(at.x, at.y), 0f) : 1000f;
                float shallow = 1f - Mathf.SmoothStep(3f, 22f, deepHere);
                var tone = new Color(Mathf.Lerp(Mathf.Pow(water.r, 2.2f), 0.022f, shallow), Mathf.Lerp(Mathf.Pow(water.g, 2.2f), 0.21f, shallow), Mathf.Lerp(Mathf.Pow(water.b, 2.2f), 0.19f, shallow));
                lensLight = new Color(tone.r * (sunNow.r * (0.35f + 0.9f * Mathf.Max(sunUp, 0f)) + 0.5f * (top.r + low.r)),
                                      tone.g * (sunNow.g * (0.35f + 0.9f * Mathf.Max(sunUp, 0f)) + 0.5f * (top.g + low.g)),
                                      tone.b * (sunNow.b * (0.35f + 0.9f * Mathf.Max(sunUp, 0f)) + 0.5f * (top.b + low.b)));
                lensSky = (low * 0.8f + top * 0.2f) + sunNow * 0.08f;
                lensToSun = (Vector3)toSun; lensSunny = (shade.SunDimmed ? shade.Sun : 1f) * Mathf.Clamp01(sunUp * 6f);
                // (the sea's own shader mirrors the same light in its underside: dimmed as the lens's is, by how deep the camera is)
                Color mirrored = lensLight * Mathf.Exp(-Mathf.Max(HeightAt((Vector3d)near.transform.position) - (float)high, 0f) / (0.85f * Mathf.Max(30f * clear, 3f)));
                m.SetVector("_UnderLight", new Vector4(mirrored.r, mirrored.g, mirrored.b, 0f));
                lensSees = 30f * clear;
                LensWanted(near, body);
            }
            m.SetVector("_OceanFoam", new Vector4(ready, QualitySettings.activeColorSpace == ColorSpace.Gamma ? 1f : 0f, waves.Breaks, (float)(waves.ShownTime % 4096.0)));

            Mark("lens");
            // ---- what the camera has drawn before the sea, for seeing the bottom through shallow water
            if (Test != 1f) Grab(near);
            Mark("grab");
            FarDepth(near, far, m);
            // (The far camera's own: where its picture before the sea is kept for the near camera's sea (FarDepth), that copy is
            // the same picture, taken at the same moment, and its own sea is handed that. A copy of its own as well was a second
            // copy of the whole picture every frame, and the camera's picture put away and taken up again once more.)
            if (far != near) { if (Test != 1f && farDepthOn != far) Grab(far); else Ungrab(far); }
            Mark("far depth");
            // (The weather's veil, Natural Light's, is laid on a camera's picture before this sea is drawn there: the sea takes
            // its veil in its own shader (ocean.glsl, at the end), and says so here, by the frame, so that the veil's own
            // pass leaves the sea and the ground under it alone.)
            Shader.SetGlobalFloat(idVeilsItself, Mathf.Max(1, Time.frameCount % 1000000));
            if (Test != 4f) Mirror(near, m); else { MirrorOff(); m.SetVector("_OceanMirrorX", Vector4.zero); }
            Mark("mirror");
            if ((Ocean.Others == null || Ocean.Others) && Test != 2f) OtherSeas.Away(body); else OtherSeas.Back();
            Mark("other seas");
            // (with the lens's own pass, no other whole-picture view of being under water: the game's (StockUnder) and Scatterer's (OtherSeas.Dry))
            StockUnder(near, far, underShader == null || Test == 5f);
            if (underShader != null && Test != 5f) OtherSeas.Dry();
            if (Test == 3f) surface.Hide();
            Mark("under, hide");
#if DEV
            lightSaid = " Light: the sun " + sunTint.r.ToString("F2") + " " + sunTint.g.ToString("F2") + " " + sunTint.b.ToString("F2") + " (the game's light " + (sunLight != null ? sunLight.intensity.ToString("F2") : "none") + "), of which " + shade.Sun.ToString("F2")
                + " reaches the camera (sky " + shade.Sky.ToString("F2") + ", grey " + shade.Grey.ToString("F2") + (shade.SunDimmed ? ", the sun's light already dimmed by the weather" : "") + "); sky overhead " + top.r.ToString("F2") + " " + top.g.ToString("F2") + " " + top.b.ToString("F2")
                + ", at the horizon " + low.r.ToString("F2") + " " + low.g.ToString("F2") + " " + low.b.ToString("F2") + ".";
#endif
            // ---- what the sea sounds like here (where the mod has its recordings: SeaSound)
            {
                Vector3d eye = (Vector3d)near.transform.position;
                float level = HeightAt(eye);
                float ground = seabed != null && SpotOf(eye, out Vector2d spot) ? seabed.At(spot.x, spot.y) : Seabed.Unknown;
                // (where the seabed's maps do not reach yet, the ground's own height there: taken for the open sea, the runway was
                // heard as a rough sea just after the craft was put there, 2026-10-24)
                if (ground == Seabed.Unknown) ground = (float)body.TerrainAltitude(lat, lon, true);
                SeaSound.Step((float)high - level, waves.HeightNow, ground, high < level, near.transform.position);
            }
            Mark("sound");
            // (the words twice a second, not every frame: a new string each frame was garbage the collector came round for)
            if (Time.unscaledTime - reportAt > 0.5f) { reportAt = Time.unscaledTime; Report = "The sea: wind " + sea.Wind.ToString("F1") + " m/s, waves " + waves.HeightNow.ToString("F1") + " m (the mean of the highest third), swell " + sea.Swell.ToString("F1") + " m every " + sea.SwellPeriod.ToString("F0") + " s."; }
            Mark("words");
        }

        // ---- the far camera's depth picture, kept for the near camera's sea
        RenderTexture farDepth, farScene;
        CommandBuffer farDepthKeep;
        Camera farDepthOn;
        static readonly int idFarDepth = Shader.PropertyToID("_OceanFarDepth"), idFarScene = Shader.PropertyToID("_OceanFarScene"), idFarZ = Shader.PropertyToID("_OceanFarZ");
        static readonly int idVeilsItself = Shader.PropertyToID("_SeaVeilsItself");
        float rainOnSea;
        Vector2 gustDrift;

        /// <summary>
        /// Where the game draws the flight scene with two cameras (OpenGL: one to 400 m, one from there on), the near
        /// camera's sea has to see the bottom past its own sight, or every shallow lying across the hand-over is drawn as
        /// deep water in a wedge with a ruled edge. The far camera's depth picture is copied as that camera draws, and
        /// handed to the sea's shader with the numbers that turn it into metres (ocean.glsl, behindAt); and with it that
        /// camera's picture as it stood before its own sea was drawn, which is what the near camera's sea then sees
        /// through its water there (not the picture so far, which has the far camera's water in it where the two
        /// cameras' sights overlap). With one camera (Direct3D 11) there is nothing to keep.
        /// </summary>
        void FarDepth(Camera near, Camera far, Material m)
        {
            if (far == null || far == near || Test == 6f) { FarDepthOff(); m.SetVector(idFarZ, Vector4.zero); return; }
            int w = Mathf.Max(far.pixelWidth, 1), h = Mathf.Max(far.pixelHeight, 1);
            if (farDepth == null || farDepth.width != w || farDepth.height != h || farDepthOn != far)
            {
                FarDepthOff();
                farDepth = new RenderTexture(w, h, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { name = "Natural Ocean: how far off the far camera's ground is", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, useMipMap = false };
                farDepth.Create();
                farScene = new RenderTexture(w, h, 0, RenderTextureFormat.DefaultHDR) { name = "Natural Ocean: the far camera's picture before its sea", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, useMipMap = false };
                farScene.Create();
                farDepthKeep = new CommandBuffer { name = "Natural Ocean: the far camera's depth and picture kept" };
                farDepthKeep.Blit(BuiltinRenderTextureType.CameraTarget, farScene);
                farDepthKeep.Blit(BuiltinRenderTextureType.Depth, farDepth);
                // (and the same picture is what the far camera's own sea sees the bottom through: see Grab, and the frame's step)
                farDepthKeep.SetGlobalTexture(idScene, farScene);
                // (and back to the camera's own picture, as after the copy of the picture: see Grab)
                farDepthKeep.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                far.AddCommandBuffer(CameraEvent.AfterForwardOpaque, farDepthKeep);
                farDepthOn = far;
            }
            // (one over (the first times the depth plus the second) is metres)
            Vector2 by = DepthBy(far);
            m.SetTexture(idFarDepth, farDepth);
            m.SetTexture(idFarScene, farScene);
            // (and the same depths are what Keystone's motion beyond the near camera reads: it copies none of its own)
            ShareFarDepth(farDepth);
            // (and how far the near camera sees; any number above a half says there are two cameras)
            m.SetVector(idFarZ, new Vector4(by.x, by.y, far.farClipPlane, near.farClipPlane));
        }

        /// <summary>
        /// (0.4.4) What turns a camera's picture of depths into metres: one over (x times the number there, and y), by the projection the
        /// camera truly draws with. Unity hands its shaders numbers worked out from how near and how far the camera sees (_ZBufferParams);
        /// over the game's range, 0.21 m to 750 km, the projection's own are rounded to what a float can hold, and the two differ:
        /// by 80 m at 20 km, 660 m at 58 km (ocean.glsl, behindAt).
        /// </summary>
        internal static Vector2 DepthBy(Camera cam)
        {
            Matrix4x4 p = cam.projectionMatrix;
            if (!SystemInfo.usesReversedZBuffer) return new Vector2(2f / p.m23, (p.m22 - 1f) / p.m23);
            p = GL.GetGPUProjectionMatrix(p, true);
            return new Vector2(1f / p.m23, p.m22 / p.m23);
        }

        // (a Keystone that has FarDepthKept, since 2026-10-18; with an older one, nothing: its motion beyond the near camera copies its own)
        static bool shareMissing;
        static void ShareFarDepth(RenderTexture depths)
        {
            if (shareMissing) return;
            try { FarMotionKept(depths); } catch (Exception) { shareMissing = true; }
        }
        static void FarMotionKept(RenderTexture depths) => Keystone.FarMotion.FarDepthKept(depths);

        void FarDepthOff()
        {
            ShareFarDepth(null);
            if (farDepthOn != null && farDepthKeep != null) farDepthOn.RemoveCommandBuffer(CameraEvent.AfterForwardOpaque, farDepthKeep);
            if (farDepthKeep != null) { farDepthKeep.Release(); farDepthKeep = null; }
            if (farDepth != null) { farDepth.Release(); Destroy(farDepth); farDepth = null; }
            if (farScene != null) { farScene.Release(); Destroy(farScene); farScene = null; }
            farDepthOn = null;
        }

        void Grab(Camera cam)
        {
            if (cam == null || grabs.ContainsKey(cam)) return;
            var c = new CommandBuffer { name = "Natural Ocean: the picture before the sea" };
            c.GetTemporaryRT(idScene, -1, -1, 0, FilterMode.Bilinear, RenderTextureFormat.DefaultHDR);
            c.Blit(BuiltinRenderTextureType.CameraTarget, idScene);
            // (and back to the camera's own picture: a copy leaves what it copied into as the place things are drawn, and the
            // rest of the camera's frame went into the copy)
            c.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            c.SetGlobalTexture(idScene, idScene);
            cam.AddCommandBuffer(CameraEvent.AfterForwardOpaque, c);
            grabs[cam] = c;
        }

        /// <summary>A camera's copy of the picture before the sea taken off (the far camera's, while FarDepth keeps that picture).</summary>
        void Ungrab(Camera cam)
        {
            if (cam == null || !grabs.TryGetValue(cam, out CommandBuffer c)) return;
            cam.RemoveCommandBuffer(CameraEvent.AfterForwardOpaque, c);
            c.Release();
            grabs.Remove(cam);
        }

        /// <summary>
        /// (Since 0.3.0.) What a world's own liquid sends back of white light from deep water. Kerbin's is the deep blue of clear
        /// sea water; every other world was drawn with it (Eve's purple sea blue). A world's own is told by the colour the game
        /// gives its water to be seen through near by (its underwater colour, which planet packs set for their own seas too):
        /// Kerbin's own sea is kept as it is, and another world's takes that colour's hue and strength against Kerbin's.
        /// </summary>
        static Color Liquid(CelestialBody body, Color kerbins)
        {
            CelestialBody home = FlightGlobals.GetHomeBody();
            if (body == null || home == null || body == home) return kerbins;
            // (the colour it has near by, where a world's own is told: the deep one is the same blue for Kerbin, Eve and Laythe alike)
            Color a = home.oceanFogColorStart.linear, b = body.oceanFogColorStart.linear;
            float la = 0.2126f * a.r + 0.7152f * a.g + 0.0722f * a.b, lb = 0.2126f * b.r + 0.7152f * b.g + 0.0722f * b.b;
            if (la < 1e-6f || lb < 1e-6f) return kerbins;
            // (a world whose water the game colours as Kerbin's: Kerbin's sea, Laythe's among them)
            if (Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) < 0.01f) return kerbins;
            float lk = 0.2126f * kerbins.r + 0.7152f * kerbins.g + 0.0722f * kerbins.b;
            // (its hue at Kerbin's sea's brightness, then as much brighter or darker as its own colour is against Kerbin's,
            // softened: the game's colours are made for looking through, not at)
            float bright = lk * Mathf.Pow(lb / la, 0.5f) / lb;
            return new Color(b.r * bright, b.g * bright, b.b * bright, kerbins.a);
        }

#if DEV
        /// <summary>(Development build: every world with a sea, its water's colours as the game has them, the colour drawn here, and its air.)</summary>
        public static string Liquids()
        {
            var b = new System.Text.StringBuilder();
            Color kerbins = new Color(0.004f, 0.030f, 0.062f);
            foreach (CelestialBody c in FlightGlobals.Bodies)
            {
                if (c == null || !c.ocean) continue;
                Color own = Liquid(c, kerbins);
                b.Append(c.bodyName).Append(": fog start ").Append(c.oceanFogColorStart).Append(", end ").Append(c.oceanFogColorEnd).Append("; drawn ").Append(own.r.ToString("F4")).Append(", ").Append(own.g.ToString("F4")).Append(", ").Append(own.b.ToString("F4"))
                 .Append("; air ").Append(AirOver(c).ToString("F2")).Append(" of Kerbin's; g ").Append((c.GeeASL * 9.80665).ToString("F2")).Append("\n");
            }
            return b.ToString();
        }
#endif

        /// <summary>The air's density over a world's sea against Kerbin's at its sea level (1.225 kg/m3): 1 on Kerbin, about five on Eve.</summary>
        static float AirOver(CelestialBody body)
        {
            if (body == null || !body.atmosphere) return 1f;
            double p = body.GetPressure(0.0), t = body.GetTemperature(0.0);
            double rho = body.GetDensity(p, t);
            return rho > 0.0 ? (float)Math.Min(Math.Max(rho / 1.225, 0.05), 20.0) : 1f;
        }

        static float Part(double where, double side) => (float)((where / side) - Math.Floor(where / side));

        static float Hash(uint x)
        {
            x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16;
            return (x & 0xFFFFFF) / 16777215f;
        }

        /// <summary>The water at a place in the scene: how high it stands against the sea's own level (m), and how fast the water itself is moving there (m/s, in the scene).</summary>
        public static float WaterAt(Vector3d world, out Vector3 flow) => WaterAt(world, out flow, out Vector2d _);

        /// <summary>The same, and where on the still sea that water belongs (on the sea's two axes, m: as the foam is kept).</summary>
        public static float WaterAt(Vector3d world, out Vector3 flow, out Vector2d place)
        {
#if DEV
            double costFrom = SeaCosts.Now;
            try {
#endif
            flow = Vector3.zero; place = new Vector2d(0.0, 0.0);
            Sea s = instance;
            CelestialBody body = FlightGlobals.currentMainBody;
            if (s == null || s.waves == null || body == null || s.placedOn != body.bodyName) return 0f;
            Vector3d fx = body.GetSurfaceNVector(0.0, 0.0), fy = body.GetSurfaceNVector(0.0, 90.0), fz = body.GetSurfaceNVector(90.0, 0.0);
            Vector3d first = fx * s.firstFixed.x + fy * s.firstFixed.y + fz * s.firstFixed.z;
            Vector3d upScene = fx * s.upWas.x + fy * s.upWas.y + fz * s.upWas.z;
            Vector3d second = Vector3d.Cross(first, upScene);
            Vector3d from = world - (body.position + upScene * body.Radius);
            double x = s.at.x + Vector3d.Dot(from, first), z = s.at.y + Vector3d.Dot(from, second);
            float height = s.waves.WaterAt(x, z, s.seabed != null ? Mathf.Max(-s.seabed.At(x, z), 0f) : 1000f, out Vector3 along, out double fromX, out double fromZ);
            flow = (Vector3)(first * along.x + upScene * along.y + second * along.z);
            place = new Vector2d(fromX, fromZ);
            return height;
        #if DEV
            } finally { SeaCosts.Add("Sea.WaterAt", costFrom); }
#endif
        }

        /// <summary>Where a place in the scene lies on the still sea's two axes (m: as the foam and the dents are kept), not following the water's own motion.</summary>
        public static bool SpotOf(Vector3d world, out Vector2d spot)
        {
            spot = new Vector2d(0.0, 0.0);
            Sea s = instance;
            CelestialBody body = FlightGlobals.currentMainBody;
            if (s == null || body == null || s.placedOn != body.bodyName) return false;
            Vector3d fx = body.GetSurfaceNVector(0.0, 0.0), fy = body.GetSurfaceNVector(0.0, 90.0), fz = body.GetSurfaceNVector(90.0, 0.0);
            Vector3d first = fx * s.firstFixed.x + fy * s.firstFixed.y + fz * s.firstFixed.z;
            Vector3d upScene = fx * s.upWas.x + fy * s.upWas.y + fz * s.upWas.z;
            Vector3d second = Vector3d.Cross(first, upScene);
            Vector3d from = world - (body.position + upScene * body.Radius);
            spot = new Vector2d(s.at.x + Vector3d.Dot(from, first), s.at.y + Vector3d.Dot(from, second));
            return true;
        }

        /// <summary>A way in the scene as a way on the sea's two axes (one long).</summary>
        public static Vector2 OnAxes(Vector3 way)
        {
            Sea s = instance;
            CelestialBody body = FlightGlobals.currentMainBody;
            if (s == null || body == null) return new Vector2(1f, 0f);
            Vector3d fx = body.GetSurfaceNVector(0.0, 0.0), fy = body.GetSurfaceNVector(0.0, 90.0), fz = body.GetSurfaceNVector(90.0, 0.0);
            Vector3d first = fx * s.firstFixed.x + fy * s.firstFixed.y + fz * s.firstFixed.z;
            Vector3d upScene = fx * s.upWas.x + fy * s.upWas.y + fz * s.upWas.z;
            Vector3d second = Vector3d.Cross(first, upScene);
            var on = new Vector2((float)Vector3d.Dot((Vector3d)way, first), (float)Vector3d.Dot((Vector3d)way, second));
            return on.sqrMagnitude > 1e-8f ? on.normalized : new Vector2(1f, 0f);
        }

        /// <summary>How deep the water is under a place on the sea's two axes (m), as the seabed's maps have it; deep where nothing is known.</summary>
        public static float DepthAtSpot(Vector2d spot)
        {
            Sea s = instance;
            if (s == null || s.seabed == null) return 1000f;
            return Mathf.Max(-s.seabed.At(spot.x, spot.y), 0f);
        }

        /// <summary>How deep the water is under a place in the scene (m), as the seabed's maps have it; deep where nothing is known.</summary>
        public static float DepthAt(Vector3d world)
        {
            Sea s = instance;
            if (s == null || s.seabed == null || !SpotOf(world, out Vector2d spot)) return 1000f;
            return Mathf.Max(-s.seabed.At(spot.x, spot.y), 0f);
        }

        /// <summary>Whether a sea is being drawn in waves just now (and so can lift what floats).</summary>
        /// <summary>(For the report and the development build: the last craft's blow on the water, as the splash was made for it.)</summary>
        public static string Blow() => Spray.LastBlow.Length > 0 ? Spray.LastBlow : "no blow yet";
        public static bool Drawn => instance != null && instance.waves != null && instance.surface != null && instance.surface.Showing;

        /// <summary>How high the sea stands over a place in the scene, against its own level (m); nothing where there is no sea drawn.</summary>
        public static float HeightAt(Vector3d world)
        {
#if DEV
            double costFrom = SeaCosts.Now;
            try {
#endif
            Sea s = instance;
            CelestialBody body = FlightGlobals.currentMainBody;
            if (s == null || s.waves == null || body == null || s.placedOn != body.bodyName) return 0f;
            Vector3d fx = body.GetSurfaceNVector(0.0, 0.0), fy = body.GetSurfaceNVector(0.0, 90.0), fz = body.GetSurfaceNVector(90.0, 0.0);
            Vector3d first = fx * s.firstFixed.x + fy * s.firstFixed.y + fz * s.firstFixed.z;
            Vector3d upScene = fx * s.upWas.x + fy * s.upWas.y + fz * s.upWas.z;
            Vector3d second = Vector3d.Cross(first, upScene);
            Vector3d from = world - (body.position + upScene * body.Radius);
            double x = s.at.x + Vector3d.Dot(from, first), z = s.at.y + Vector3d.Dot(from, second);
            return s.waves.HeightAt(x, z, s.seabed != null ? Mathf.Max(-s.seabed.At(x, z), 0f) : 1000f);
        #if DEV
            } finally { SeaCosts.Add("Sea.HeightAt", costFrom); }
#endif
        }

        /// <summary>The sea's sky under rain or a dark deck (see where the light is set): how bright overhead against the horizon's grey, and how much of the horizon's grey is kept.</summary>
        public static float FlatTop = 1.15f, FlatLow = 0.85f;
#if DEV
        /// <summary>(Development build: the sea's flat sky tried: "1.15 0.85", overhead against the horizon and the horizon's share; "2.6 1" is as until 2026-11-11.)</summary>
        public static string SkyFlat(string words)
        {
            string[] w = (words ?? "").Trim().Split(' ');
            if (w.Length == 2) { FlatTop = float.Parse(w[0], System.Globalization.CultureInfo.InvariantCulture); FlatLow = float.Parse(w[1], System.Globalization.CultureInfo.InvariantCulture); }
            return "the sea's sky under rain: overhead " + FlatTop + " times the horizon's grey, the horizon's " + FlatLow + " of it";
        }
        /// <summary>(Development build: a sea held for a test: "wind 12", "swell 2", "to 90" (degrees round from the sea's first axis), "go" lets all go.)</summary>
        public static string Try(string words)
        {
            string[] w = (words ?? "").Split(' ');
            if (w.Length == 1 && w[0] == "go") { heldWind = -1f; heldSwell = -1f; heldTo = float.NaN; heldCross = float.NaN; return "the sea as the weather has it"; }
            for (int n = 0; n + 1 < w.Length; n += 2)
            {
                float v = float.Parse(w[n + 1], System.Globalization.CultureInfo.InvariantCulture);
                if (w[n] == "wind") heldWind = v; else if (w[n] == "swell") heldSwell = v; else if (w[n] == "to") heldTo = v * Mathf.Deg2Rad; else if (w[n] == "cross") heldCross = v;
            }
            return "held: wind " + heldWind + " m/s, swell " + heldSwell + " m";
        }

        /// <summary>(Development build: every camera, where it is from the craft and what it draws.)</summary>
        public static string Cams()
        {
            var b = new System.Text.StringBuilder();
            Vessel v = FlightGlobals.ActiveVessel;
            foreach (Camera c in Camera.allCameras)
            {
                Vector3 from = v != null ? c.transform.position - (Vector3)v.CoMD : c.transform.position;
                b.Append(c.name).Append(": ").Append(from.magnitude.ToString("F0")).Append(" m from the craft, depth ").Append(c.depth).Append(", near ").Append(c.nearClipPlane.ToString("F2")).Append(" far ").Append(c.farClipPlane.ToString("F0"))
                 .Append(", clears ").Append(c.clearFlags).Append(", mask ").Append(Convert.ToString(c.cullingMask, 16)).Append(c.targetTexture != null ? ", into " + c.targetTexture.name : "").Append(c.enabled ? "" : " (off)").Append("\n");
            }
            return b.ToString();
        }

        /// <summary>(Development build: the game's mirror balls, the pictures of the surroundings that shiny parts mirror.)</summary>
        public static string Probes()
        {
            var b = new System.Text.StringBuilder();
            foreach (ReflectionProbe p in UnityEngine.Object.FindObjectsOfType<ReflectionProbe>())
            {
                b.Append(p.name).Append(" on ").Append(p.transform.parent != null ? p.transform.parent.name : "nothing").Append(": ").Append(p.mode).Append(", ").Append(p.refreshMode).Append(", ").Append(p.resolution).Append(" px, hdr ").Append(p.hdr)
                 .Append(", mask ").Append(Convert.ToString(p.cullingMask, 16)).Append(", clears ").Append(p.clearFlags).Append(", near ").Append(p.nearClipPlane).Append(" far ").Append(p.farClipPlane).Append(", size ").Append(p.size)
                 .Append(", importance ").Append(p.importance).Append(", texture ").Append(p.texture != null ? p.texture.name + " " + p.texture.width + " mips " + p.texture.mipmapCount : "none").Append(p.enabled ? "" : " (off)").Append("\n");
            }
            CelestialBody home = FlightGlobals.currentMainBody;
            b.Append("under water, the game's own: fog colour ").Append(Shader.GetGlobalColor("_UnderwaterFogColor")).Append(", least distance ").Append(Shader.GetGlobalFloat("_UnderwaterMinAlphaFogDistance")).Append(", most albedo ").Append(Shader.GetGlobalFloat("_UnderwaterMaxAlbedoFog"))
             .Append(", most alpha ").Append(Shader.GetGlobalFloat("_UnderwaterMaxAlphaFog")).Append(", albedo scale ").Append(Shader.GetGlobalFloat("_UnderwaterAlbedoDistanceScalar")).Append(", alpha scale ").Append(Shader.GetGlobalFloat("_UnderwaterAlphaDistanceScalar"))
             .Append("; camera ").Append(Shader.GetGlobalVector("_LocalCameraPos")).Append(" dir ").Append(Shader.GetGlobalVector("_LocalCameraDir")).Append("\n");
            if (home != null) b.Append(home.bodyName).Append(": oceanUseFog ").Append(home.oceanUseFog).Append(", fog start ").Append(home.oceanFogColorStart).Append(" end ").Append(home.oceanFogColorEnd).Append(", density start ").Append(home.oceanFogDensityStart)
                .Append(" end ").Append(home.oceanFogDensityEnd).Append(", sun base ").Append(home.oceanSunBase).Append(" per metre ").Append(home.oceanSunAltMult).Append(" least ").Append(home.oceanSunMin).Append(", density ").Append(home.oceanDensity).Append("\n");
            b.Append("fog now: ").Append(RenderSettings.fog).Append(' ').Append(RenderSettings.fogMode).Append(' ').Append(RenderSettings.fogColor).Append(" density ").Append(RenderSettings.fogDensity).Append("\n");
            b.Append("default: ").Append(RenderSettings.defaultReflectionMode).Append(", custom ").Append(RenderSettings.customReflection != null ? RenderSettings.customReflection.name : "none").Append(", intensity ").Append(RenderSettings.reflectionIntensity)
             .Append("; skybox ").Append(RenderSettings.skybox != null ? RenderSettings.skybox.name : "none").Append("; ambient ").Append(RenderSettings.ambientMode).Append(" ").Append(RenderSettings.ambientLight);
            return b.ToString();
        }

        /// <summary>
        /// (Development build: the ground along lines running east, to find a shore of a given kind: "step count north-offset
        /// east-start" in metres; or "find east-start east-end north-from north-to north-step": for each line, where the
        /// ground first goes under the sea and how far on it is 2 m and 5 m deep, which is how gently that shore shelves.)
        /// </summary>
        public static string Ground(string words)
        {
            Vessel v = FlightGlobals.ActiveVessel;
            CelestialBody body = FlightGlobals.currentMainBody;
            if (v == null || body == null || body.pqsController == null) return "no ground to ask";
            string[] w = (words ?? "").Split(' ');
            double perDegree = body.Radius * Math.PI / 180.0;
            double lat = v.latitude, lon = v.longitude;
            double High(double east, double north) => body.pqsController.GetSurfaceHeight(body.GetRelSurfaceNVector(lat + north / perDegree, lon + east / (perDegree * Math.Cos(lat * Math.PI / 180.0)))) - body.Radius;
            var b = new System.Text.StringBuilder();
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (w.Length > 0 && w[0] == "find")
            {
                double from = double.Parse(w[1], inv), to = double.Parse(w[2], inv), northFrom = double.Parse(w[3], inv), northTo = double.Parse(w[4], inv), northStep = double.Parse(w[5], inv);
                for (double north = northFrom; north <= northTo; north += northStep)
                {
                    double edge = double.NaN, two = double.NaN, five = double.NaN, was = High(from, north);
                    for (double east = from; east <= to; east += 5.0)
                    {
                        double h = High(east, north);
                        if (double.IsNaN(edge) && was >= 0.0 && h < 0.0) edge = east;
                        if (!double.IsNaN(edge) && double.IsNaN(two) && h < -2.0) two = east;
                        if (!double.IsNaN(edge) && double.IsNaN(five) && h < -5.0) { five = east; break; }
                        was = h;
                    }
                    b.Append("north ").Append(north.ToString("F0")).Append(": the water's edge at ").Append(edge.ToString("F0")).Append(" m east, 2 m deep ").Append((two - edge).ToString("F0")).Append(" m on, 5 m deep ").Append((five - edge).ToString("F0")).Append(" m on\n");
                }
                return b.ToString();
            }
            double step = w.Length > 0 && w[0] != "" ? double.Parse(w[0], inv) : 100.0;
            int count = w.Length > 1 ? int.Parse(w[1]) : 40;
            double off = w.Length > 2 ? double.Parse(w[2], inv) : 0.0, start = w.Length > 3 ? double.Parse(w[3], inv) : 0.0;
            b.Append("north ").Append(off.ToString("F0")).Append(", from ").Append(start.ToString("F0")).Append(" m east every ").Append(step.ToString("F0")).Append(" m:");
            for (int n = 0; n < count; n++) b.Append(' ').Append(High(start + n * step, off).ToString("F1"));
            return b.ToString();
        }

        /// <summary>(Development build: the ground and the time to the shore along a line from the camera's point of the sea: "east-step north-step count", metres.)</summary>
        public static string Shore(string words)
        {
            Sea s = instance;
            if (s == null || s.seabed == null) return "no seabed yet";
            string[] w = (words ?? "").Split(' ');
            double stepX = w.Length > 0 && w[0] != "" ? double.Parse(w[0], System.Globalization.CultureInfo.InvariantCulture) : 4.0;
            double stepZ = w.Length > 1 ? double.Parse(w[1], System.Globalization.CultureInfo.InvariantCulture) : 0.0;
            int count = w.Length > 2 ? int.Parse(w[2]) : 30;
            return "from the camera's point, ground/seconds to the shore every " + stepX + ", " + stepZ + " m: " + s.seabed.Line(s.at.x, s.at.y, stepX, stepZ, count) + "; " + s.seabed.Waiting + " points still to ask";
        }

        /// <summary>(Development build: what one of the game's own types has: its fields, properties and methods whose names hold a word: "PartBuoyancy" or "PhysicsGlobals Buoyancy".)</summary>
        public static string Api(string words)
        {
            string[] w = (words ?? "").Split(' ');
            Type type = null;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                try { foreach (Type t in a.GetTypes()) if (t.Name == w[0]) { type = t; break; } } catch { }
                if (type != null) break;
            }
            if (type == null) return "no type " + w[0];
            string word = w.Length > 1 ? w[1].ToLowerInvariant() : "";
            const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            object one = null;
            PropertyInfo instanceOf = type.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
            if (instanceOf != null) try { one = instanceOf.GetValue(null, null); } catch { }
            var b = new System.Text.StringBuilder(type.FullName + (type.BaseType != null ? " : " + type.BaseType.Name : "") + "\n");
            foreach (FieldInfo f in type.GetFields(All))
            {
                if (word != "" && !f.Name.ToLowerInvariant().Contains(word)) continue;
                string value = "";
                try { if (f.IsStatic) value = " = " + f.GetValue(null); else if (one != null) value = " = " + f.GetValue(one); } catch { }
                b.Append(f.IsPublic ? "  " : "  (private) ").Append(f.IsStatic ? "static " : "").Append(f.FieldType.Name).Append(' ').Append(f.Name).Append(value).Append("\n");
            }
            foreach (PropertyInfo q in type.GetProperties(All))
            {
                if (word != "" && !q.Name.ToLowerInvariant().Contains(word)) continue;
                string value = "";
                try { MethodInfo g = q.GetGetMethod(true); if (g != null && g.GetParameters().Length == 0) { if (g.IsStatic) value = " = " + q.GetValue(null, null); else if (one != null) value = " = " + q.GetValue(one, null); } } catch { }
                b.Append("  property ").Append(q.PropertyType.Name).Append(' ').Append(q.Name).Append(q.CanWrite ? " (can be set)" : "").Append(value).Append("\n");
            }
            foreach (MethodInfo m2 in type.GetMethods(All))
            {
                if (m2.IsSpecialName || (word != "" && !m2.Name.ToLowerInvariant().Contains(word))) continue;
                b.Append(m2.IsPublic ? "  " : "  (private) ").Append(m2.IsStatic ? "static " : "").Append(m2.ReturnType.Name).Append(' ').Append(m2.Name).Append('(');
                ParameterInfo[] ps = m2.GetParameters();
                for (int k = 0; k < ps.Length; k++) b.Append(k > 0 ? ", " : "").Append(ps[k].ParameterType.Name).Append(' ').Append(ps[k].Name);
                b.Append(")\n");
            }
            return b.ToString();
        }

        /// <summary>(Development build: the craft being flown against the water: how high its middle is, how high the water stands there, how fast it moves, whether the game would let it be saved.)</summary>
        public static string Craft()
        {
            Vessel v = FlightGlobals.ActiveVessel;
            if (v == null) return "no craft";
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            double alt = v.mainBody.GetAltitude(v.CoMD);
            float water = WaterAt(v.CoMD, out Vector3 flow);
            Vector3d up = (v.CoMD - v.mainBody.position).normalized;
            float drag = v.rootPart != null && v.rootPart.rb != null ? v.rootPart.rb.drag : -1f;
            return alt.ToString("F2", inv) + " " + water.ToString("F2", inv) + " " + v.srfSpeed.ToString("F2", inv) + " " + v.verticalSpeed.ToString("F2", inv) + " " + v.situation + " " + v.IsClearToSave() + " " + (v.IsRecoverable ? "recoverable" : "not-recoverable")
                + " " + Vector3.Dot(flow, (Vector3)up).ToString("F2", inv) + " " + drag.ToString("F2", inv);
        }

        /// <summary>
        /// (Development build: what one of the game's own methods does, as the steps it is compiled to, with the names of what
        /// it reads, writes and calls: "PartBuoyancy FixedUpdate". For working with the game's own reckoning, not round it.)
        /// </summary>
        public static string Il(string words)
        {
            string[] w = (words ?? "").Split(' ');
            Type type = null;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                try { foreach (Type t in a.GetTypes()) if (t.Name == w[0]) { type = t; break; } } catch { }
                if (type != null) break;
            }
            if (type == null || w.Length < 2) return "no type " + w[0];
            MethodInfo method = type.GetMethod(w[1], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            if (method == null) return "no method " + w[1];
            MethodBody body = method.GetMethodBody();
            byte[] il = body.GetILAsByteArray();
            var one = new Dictionary<short, System.Reflection.Emit.OpCode>();
            foreach (FieldInfo f in typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var op = (System.Reflection.Emit.OpCode)f.GetValue(null);
                one[op.Value] = op;
            }
            var b = new System.Text.StringBuilder();
            Module module = method.Module;
            Type[] typeArgs = type.IsGenericType ? type.GetGenericArguments() : null, methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
            int at = 0;
            int from = w.Length > 2 ? int.Parse(w[2]) : 0, to = w.Length > 3 ? int.Parse(w[3]) : int.MaxValue;
            while (at < il.Length)
            {
                int began = at;
                short code = il[at++];
                if (code == 0xFE) code = (short)(0xFE00 | il[at++]);
                if (!one.TryGetValue(code, out System.Reflection.Emit.OpCode opcode)) { b.Append(began.ToString("X4")).Append(" ?\n"); continue; }
                string operand = "";
                switch (opcode.OperandType)
                {
                    case System.Reflection.Emit.OperandType.InlineNone: break;
                    case System.Reflection.Emit.OperandType.ShortInlineBrTarget: operand = "-> " + (at + 1 + (sbyte)il[at]).ToString("X4"); at += 1; break;
                    case System.Reflection.Emit.OperandType.InlineBrTarget: operand = "-> " + (at + 4 + BitConverter.ToInt32(il, at)).ToString("X4"); at += 4; break;
                    case System.Reflection.Emit.OperandType.ShortInlineI: case System.Reflection.Emit.OperandType.ShortInlineVar: operand = il[at].ToString(); at += 1; break;
                    case System.Reflection.Emit.OperandType.InlineVar: operand = BitConverter.ToInt16(il, at).ToString(); at += 2; break;
                    case System.Reflection.Emit.OperandType.InlineI: operand = BitConverter.ToInt32(il, at).ToString(); at += 4; break;
                    case System.Reflection.Emit.OperandType.InlineI8: operand = BitConverter.ToInt64(il, at).ToString(); at += 8; break;
                    case System.Reflection.Emit.OperandType.ShortInlineR: operand = BitConverter.ToSingle(il, at).ToString("R", System.Globalization.CultureInfo.InvariantCulture); at += 4; break;
                    case System.Reflection.Emit.OperandType.InlineR: operand = BitConverter.ToDouble(il, at).ToString("R", System.Globalization.CultureInfo.InvariantCulture); at += 8; break;
                    case System.Reflection.Emit.OperandType.InlineString: try { operand = "\"" + module.ResolveString(BitConverter.ToInt32(il, at)) + "\""; } catch { operand = "(string)"; } at += 4; break;
                    case System.Reflection.Emit.OperandType.InlineSwitch: { int n = BitConverter.ToInt32(il, at); at += 4 + 4 * n; operand = "(switch of " + n + ")"; break; }
                    default:
                        try
                        {
                            MemberInfo m = module.ResolveMember(BitConverter.ToInt32(il, at), typeArgs, methodArgs);
                            operand = (m.DeclaringType != null ? m.DeclaringType.Name + "." : "") + m.Name;
                        }
                        catch { operand = "(member)"; }
                        at += 4; break;
                }
                if (began >= from && began <= to) b.Append(began.ToString("X4")).Append(' ').Append(opcode.Name).Append(' ').Append(operand).Append("\n");
            }
            return b.ToString();
        }

        /// <summary>(Development build: the numbers the white water goes by, set while the game runs; and "fetch 150": how many
        /// kilometres of open water the wind is taken to have blown over.)</summary>
        static void TuneFetch(float km) { Reach = km * 1000f; }
        /// <summary>(Development build: the sea's rings drawn whole by both cameras, as before, or only what they see.)</summary>
        public static string WatchRings(string n) { if (n == "read") { string t = Surface.Watched.ToString(); Surface.Watched.Length = 0; return t; } Surface.Watching = int.Parse(n); Surface.Watched.Length = 0; return "watching"; }
        public static string CutLag() => Surface.Lag();
        public static string Misses(string what) => Surface.Misses(what);
        public static string WholeTiles() { Surface.WholeTiles = !Surface.WholeTiles; return Surface.WholeTiles ? "every tile kept, the rings by the cameras' ranges" : "the tiles cut again"; }
        public static string AllRings() { Surface.AllRings = !Surface.AllRings; return Surface.AllRings ? "every ring drawn by both cameras, the tiles still cut" : "the rings by the cameras' ranges again"; }
        public static string WholeSea() { Surface.DrawWhole = !Surface.DrawWhole; return Surface.DrawWhole ? "the sea drawn whole by both cameras, as before" : "the sea drawn where the cameras see it"; }

        /// <summary>(Development build: the numbers the white water goes by, set while the game runs: "eased 0.2 runs 0.5 ragged 0.14
        /// soft 0.05 longer 0.5 outright 0.1 show 0"; with nothing, what they are.)</summary>
        public static string Tune(string words)
        {
            string[] w = (words ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int n = 0; n + 1 < w.Length; n += 2)
            {
                float v = float.Parse(w[n + 1], System.Globalization.CultureInfo.InvariantCulture);
                switch (w[n])
                {
                    case "eased": Foam.Eased = v; break;
                    case "ragged": Foam.Ragged = v; break;
                    case "soft": Foam.Soft = v; break;
                    case "runs": Foam.Runs = v; break;
                    case "band": Foam.Band = v; break;
                    case "longer": Waves.Longer = v; break;
                    case "outright": Waves.Outright = v; break;
                    case "show": Foam.Show = v; break;
                    case "fetch": TuneFetch(v); break;
                    case "climbs": Climbs = v; break;
                    case "mapped": Mapped = v; break;
                    case "lens": LensShow = v; break;
                    case "rays": Rays = v; break;
                    case "curl": Curl = v; break;
                    case "lip": Lip = v; break;
                    case "plungefrom": Plunge.x = v; break;
                    case "plungeto": Plunge.y = v; break;
                    case "plungealone": PlungeAlone = v; break;
                    case "white": if (instance != null && instance.waves != null) instance.waves.White = v; break;
                    case "plain": Waves.PlainTimes = v; break;
                    case "streaks": Foam.Streaks = v; break;
                    case "rows": Foam.Rows = v; break;
                    case "lasts": Foam.Lasts = v; break;
                    case "spray": Spray.Much = v; break;
                    default: return "no such number: " + w[n];
                }
            }
            return "eased " + Foam.Eased + " runs " + Foam.Runs + " band " + Foam.Band + " ragged " + Foam.Ragged + " soft " + Foam.Soft + " longer " + Waves.Longer + " outright " + Waves.Outright + " plain " + Waves.PlainTimes + " streaks " + Foam.Streaks + " fetch " + Reach / 1000f + " rows " + Foam.Rows + " lasts " + Foam.Lasts + " spray " + Spray.Much + " show " + Foam.Show + " plunge " + Plunge.x + " to " + Plunge.y + (PlungeAlone > 0.5f ? " alone" : "");
        }

        /// <summary>
        /// (Development build: whether the small copy of the white water, which is read back from the graphics card for the
        /// spray, lies the way the maps themselves do. "lay 40 10": white water laid for four seconds 40 m along the sea's
        /// first axis and 10 m along its second from the camera's point of the sea, as a hull would churn it. "read": where
        /// the copy has water breaking this moment, as the spray takes it, in the same measure. The two must agree: a
        /// picture read back can come the other way up on one system than on another (asked of Direct3D, 2026-10-11).)
        /// </summary>
        /// <summary>(Development build: where the point of the sea under the camera is on the sea's two axes, the camera's up in the planet's axes, and the game's clock.)</summary>
        public static string AtNow()
        {
            Sea s = instance;
            if (s == null) return "no sea";
            return "at " + s.at.x.ToString("F2") + ", " + s.at.y.ToString("F2") + "; up " + s.upWas.x.ToString("F7") + ", " + s.upWas.y.ToString("F7") + ", " + s.upWas.z.ToString("F7") + "; ut " + Planetarium.GetUniversalTime().ToString("F2") + "; rotating frame " + FlightGlobals.RefFrameIsRotating + "; seabed waiting " + (s.seabed != null ? s.seabed.Waiting.ToString() : "-");
        }

        public static string SeenTest(string words)
        {
            string[] w = (words ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (w.Length >= 3 && w[0] == "lay")
            {
                seenMark = new Vector2(float.Parse(w[1], inv), float.Parse(w[2], inv));
                seenMarkUntil = Time.unscaledTime + 4f;
                return "white water laid at " + seenMark.x.ToString("F1", inv) + ", " + seenMark.y.ToString("F1", inv) + " for four seconds";
            }
            Sea s = instance;
            if (s == null || s.foam == null) return "no white water yet";
            Unity.Collections.NativeArray<Color32> seen = s.foam.Seen(out bool there);
            if (!there) return "nothing read back yet";
            var b = new System.Text.StringBuilder("laid at " + seenMark.x.ToString("F1", inv) + ", " + seenMark.y.ToString("F1", inv) + (Time.unscaledTime < seenMarkUntil ? " (still being laid)" : " (no longer laid)") + "; breaking, as read back:");
            for (int l = 0; l < 3; l++)
            {
                double sumX = 0.0, sumZ = 0.0; int count = 0;
                for (int j = 0; j < Foam.SeenAcross; j++)
                    for (int i = 0; i < Foam.SeenAcross; i++)
                    {
                        Color32 c = seen[j * Foam.SeenAcross + i];
                        if ((l == 0 ? c.r : l == 1 ? c.g : c.b) < 236) continue;
                        s.foam.SeenWhere(l, i, j, out double x, out double z);
                        sumX += x - s.at.x; sumZ += z - s.at.y; count++;
                    }
                b.Append(" map ").Append(l).Append(" (").Append(s.foam.Texel[l].ToString("F3", inv)).Append(" m): ").Append(count).Append(" points");
                if (count > 0) b.Append(", their middle at ").Append((sumX / count).ToString("F1", inv)).Append(", ").Append((sumZ / count).ToString("F1", inv));
                b.Append(";");
            }
            return b.ToString();
        }
        static Vector2 seenMark;
        static float seenMarkUntil = -1f;

        /// <summary>(For the development build: the white water's read-back skipped after the first, and back.)</summary>
        public static string SkipSeen() { Foam.SkipSeen = !Foam.SkipSeen; return Foam.SkipSeen ? "the white water's read-back skipped" : "the white water read back as the game can"; }

        /// <summary>
        /// (Development build: whether the lens's map of the water's height round the glass lies the way the lens's pass
        /// reads it. "keep": from now on the map is drawn once more each frame into a picture that is kept. "read": that
        /// picture read back and held against the waves' own heights at the same places, four ways: as the pass reads it,
        /// with the sea's second axis turned over, with its first, with both. The first must be the nearest by far. Stop the
        /// clock first (PhotoStudio.Exhibit.Still "on"), or the sea has moved between the drawing and the asking. "drop":
        /// no more kept. Asked of Direct3D, 2026-10-11: there a picture's first row is its top, and depth runs the other way.)
        /// </summary>
        public static string MapTest(string words)
        {
            words = (words ?? "").Trim();
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (words == "keep")
            {
                if (mapKept == null)
                {
                    mapKept = new RenderTexture(MapSide, MapSide, 16, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { name = "Natural Ocean: the lens's map, kept for a test", filterMode = FilterMode.Point };
                    mapKept.Create();
                }
                return "the lens's map is kept from now on";
            }
            if (words == "drop")
            {
                if (mapKept != null) { mapKept.Release(); Destroy(mapKept); mapKept = null; }
                return "no map kept";
            }
            Sea s = instance;
            CelestialBody body = FlightGlobals.currentMainBody;
            if (s == null || mapKept == null || mapFrame < 0 || body == null) return "no map kept yet (\"keep\" first, with the lens at the water)";
            var read = new Texture2D(MapSide, MapSide, TextureFormat.RGBAFloat, false, true);
            RenderTexture before = RenderTexture.active;
            RenderTexture.active = mapKept;
            read.ReadPixels(new Rect(0, 0, MapSide, MapSide), 0, 0, false);
            RenderTexture.active = before;
            Color[] px = read.GetPixels();
            Destroy(read);
            double glassHigh = body.GetAltitude((Vector3d)mapGlass);
            var sums = new double[4]; var means = new double[4];
            int there = 0, asked = 0;
            double least = 1e9, most = -1e9;
            const int Step = 8;
            for (int j = Step / 2; j < MapSide; j += Step)
                for (int i = Step / 2; i < MapSide; i += Step)
                {
                    asked++;
                    Color c = px[j * MapSide + i];
                    if (c.a < 0.999f) continue;
                    there++;
                    least = Math.Min(least, c.r); most = Math.Max(most, c.r);
                    float x = ((i + 0.5f) / MapSide * 2f - 1f) * mapHalf, y = ((j + 0.5f) / MapSide * 2f - 1f) * mapHalf;
                    for (int way = 0; way < 4; way++)
                    {
                        Vector3 place = mapGlass + s.lensFirst * ((way & 2) != 0 ? -x : x) + s.lensSecond * ((way & 1) != 0 ? -y : y);
                        double waves = HeightAt((Vector3d)place) - glassHigh;
                        sums[way] += (c.r - waves) * (c.r - waves); means[way] += c.r - waves;
                    }
                }
            if (there == 0) return "the map kept has nothing of the sea in it (" + asked + " places asked; drawn at frame " + mapFrame + ", now " + Time.frameCount + ")";
            return "the map kept (half a side " + mapHalf.ToString("F3", inv) + " m, drawn " + (Time.frameCount - mapFrame) + " frames ago): the sea at " + there + " of " + asked + " places, standing " + least.ToString("F3", inv) + " to " + most.ToString("F3", inv)
                + " m over the middle of the glass, " + (means[0] / there).ToString("F3", inv) + " m higher in the mean than the waves' own numbers have it; its shape off theirs by (root mean square with that mean taken out, m): as read "
                + Shape(0) + "; second axis turned over " + Shape(1) + "; first axis turned over " + Shape(2) + "; both " + Shape(3);
            string Shape(int way) => Math.Sqrt(Math.Max(sums[way] / there - (means[way] / there) * (means[way] / there), 0.0)).ToString("F4", inv);
        }
        static RenderTexture mapKept;
        static Vector3 mapGlass;
        static float mapHalf;
        static int mapFrame = -1;

        /// <summary>(Development build: the white water's four maps written to a picture.)</summary>
        public static string FoamDump(string path) => instance != null && instance.foam != null ? instance.foam.Dump(path) : "no foam yet";

        /// <summary>(Development build: what the sea is doing and what it costs.)</summary>
        public static string Say()
        {
            Sea s = instance;
            if (s == null || s.waves == null) return Report + " (no waves yet) " + why;
            var b = new System.Text.StringBuilder(Report);
            b.Append(lightSaid);
            if (LensOn) b.Append(" ").Append(LensSaid);
            b.Append(" The game keeps its picture as ").Append(QualitySettings.activeColorSpace).Append(".");
            CelestialBody body = FlightGlobals.currentMainBody;
            Camera cam = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
            if (body != null && cam != null && Planetarium.fetch != null)
            {
                Vector3d upS = ((Vector3d)cam.transform.position - body.position).normalized, sun = ((Vector3d)Planetarium.fetch.Sun.position - (Vector3d)cam.transform.position).normalized;
                Vector3d east = Vector3d.Cross(upS, body.GetSurfaceNVector(90.0, 0.0)).normalized, north = Vector3d.Cross(east, upS);
                b.Append(" The sun stands ").Append((Math.Asin(Vector3d.Dot(sun, upS)) * 57.2958).ToString("F0")).Append(" degrees up, heading ").Append(((Math.Atan2(Vector3d.Dot(sun, east), Vector3d.Dot(sun, north)) * 57.2958 + 360.0) % 360.0).ToString("F0")).Append(".");
            }
            b.Append(" Breaking: ").Append((100f * s.waves.Breaking).ToString("F2")).Append("% of the sea at a time; each size of wave where squeezed below");
            for (int n = 0; n < s.waves.Levels.Length; n++) b.Append(n == 0 ? " " : ", ").Append(s.waves.Levels[n] < -8f ? "never" : s.waves.Levels[n].ToString("F2") + " to begin, " + s.waves.Plain[n].ToString("F2")).Append(" (").Append((100f * s.waves.Shares[n]).ToString("F0")).Append("%)");
            b.Append(". All slopes ").Append(s.waves.RoughNow.ToString("F4"))
             .Append(" in the mean square (Cox and Munk: ").Append((0.003 + 0.00512 * s.sea.Wind).ToString("F4")).Append("); the fourth power to ").Append(s.waves.Stretch.ToString("F1")).Append(" peaks, ripples times ").Append(s.waves.Ripples.ToString("F2")).Append(".");
            b.Append(" The waves took ").Append(s.waves.Took.ToString("F1")).Append(" ms on their threads. Patches (as shaped, then as measured):");
            foreach (Cascade c in s.waves.Patch)
            {
                double sum = 0.0, sum2 = 0.0; float least = 1e9f, most = -1e9f, fold = 1e9f; int all = c.N * c.N;
                for (int k = 0; k < all; k++) { float h = c.Moved[4 * k + 1]; sum += h; sum2 += (double)h * h; least = Mathf.Min(least, h); most = Mathf.Max(most, h); fold = Mathf.Min(fold, c.Moved[4 * k + 3]); }
                double mean = sum / all;
                b.Append("\n  ").Append(c.Side.ToString("F2")).Append(" m: ").Append(c.Height.ToString("F3")).Append(" m high, slope ").Append(Mathf.Sqrt(c.Roughness).ToString("F3"))
                 .Append("; ").Append((4.0 * Math.Sqrt(Math.Max(sum2 / all - mean * mean, 0.0))).ToString("F3")).Append(" m (").Append(least.ToString("F2")).Append(" to ").Append(most.ToString("F2")).Append("), most squeezed ").Append(fold.ToString("F2"));
            }
            b.Append("\n");
            if (s.foam != null) b.Append("\n").Append(s.foam.Measure()).Append("\n");
            if (s.weed != null) b.Append(" Seaweed: ").Append(s.weed.Plants).Append(" plants in ").Append(s.weed.Plots).Append(" squares.");
            if (s.spray != null) b.Append(" Spray: ").Append(s.spray.Bursts).Append(" bursts a second, ").Append(s.spray.Alive).Append(" puffs in the air, lit ").Append(Spray.LastLight.r.ToString("F2")).Append(" ").Append(Spray.LastLight.g.ToString("F2")).Append(" ").Append(Spray.LastLight.b.ToString("F2")).Append(".");
            b.Append(" Floating: ").Append(Floating.Lifted).Append(" parts told a water level, from ").Append(Floating.Lowest.ToString("F2")).Append(" to ").Append(Floating.Highest.ToString("F2")).Append(" m.");
            if (s.seabed != null) b.Append(" The ground under the camera's point of the sea stands ").Append(s.seabed.At(s.at.x, s.at.y).ToString("F1")).Append(" m against the sea's level; ").Append(s.seabed.Waiting).Append(" points of its maps still to ask.");
            b.Append(" at ").Append(s.at.x.ToString("F0")).Append(", ").Append(s.at.y.ToString("F0")).Append("; under the camera the water stands ").Append(HeightAt((Vector3d)FlightCamera.fetch.mainCamera.transform.position).ToString("F2")).Append(" m; other seas: ").Append(OtherSeas.Report);
            return b.ToString();
        }
#endif
    }

    /// <summary>
    /// The other seas, put out of sight where this one is drawn. The game's own (a second planet-sized mesh): its pieces
    /// kept from being drawn (see Put). Scatterer's: drawn with nothing of it showing, by the two numbers its sea's material has for
    /// fading the sea out as the planet's own picture takes over from orbit (how much of it shows, and whether it writes
    /// how far off it is), set to nothing just before each camera draws, after Scatterer has set them for that camera.
    /// (Its settings are never touched from here: it writes them back to the user's file. Its sea's meshes are not switched
    /// off, as was tried first: something it does once a frame hangs on their being drawn, and without it the screen kept an
    /// old picture of whatever had been near the camera. Nor can its sea be sunk under ours by the radius its material is
    /// given, tried second: where its sea stands is worked out before that.)
    ///
    /// (Since 0.3.0.) Drawn with nothing showing, Scatterer's sea was still worked out every frame: some fifty render passes and
    /// seven rebuilds of mipmaps a frame (the rendering chat's count), much of what the graphics card does at the pad, for nothing
    /// seen. So where this sea is drawn, Scatterer's on that world is stopped (see Stop): taken away as Scatterer itself takes it
    /// away when a scene is left, after which it goes on as over a world without a sea; and made again as Scatterer makes it (see
    /// Rebuild) when this sea is not drawn there (switched off, its setting off, too high). Not in the ten seconds after one was
    /// made again, so that a camera hovering at a limit does not make and take it over and over.
    /// </summary>
    static class OtherSeas
    {
        public static string Report = "none looked for";
        // (the game's own sea: its spheres on this world, and the pieces of them that are kept from being drawn just now)
        static readonly List<PQS> stockSeas = new List<PQS>();
        static HashSet<MeshRenderer> kept = new HashSet<MeshRenderer>(), keptNow = new HashSet<MeshRenderer>();
        static bool stockHooked;
        static readonly List<Material> faded = new List<Material>();
        static float looked = -10f;
        static Type scatterers;
        static FieldInfo scatterersMaterial, scatterersUnder, scatterersIs;
        static MethodInfo scatterersToggle;
        static readonly List<UnityEngine.Object> nodes = new List<UnityEngine.Object>();
        static readonly List<UnityEngine.Object> found = new List<UnityEngine.Object>();     // (Scatterer's sea objects as last looked for)
        static CelestialBody soughtOn; static float soughtAt = -1000f, seekEvery; static int soughtBand = int.MinValue;
        static readonly List<Component> onCamera = new List<Component>();
        static bool scattererSought, hooked;
        // (since 0.3.0: Scatterer's sea stopped while this one is drawn, and what is needed to stop it and make it again)
        static FieldInfo nodeManager, managerOcean, managerBody, scattererSettings, settingsFoam, scattererCamera;
        static PropertyInfo scattererInstance;
        static MethodInfo nodeInit, managerSky, skyOceanUniforms;
        static Type scatterFft, scatterCaps;
        static bool canStop, leaving, leavingHooked;
        static readonly List<object> stopped = new List<object>();             // (Scatterer's managers whose sea is stopped: plain objects, not components)
        static float madeAgainAt = -100f;
        /// <summary>
        /// (On since 2026-11-05, the owner's choice: drawn with nothing showing, as until then, Scatterer's sea showed on a frame
        /// the camera had turned, a light blue band standing above the horizon in a fast swing over the sea, "like a flat plane
        /// ocean that's vertical" (the owner, 2026-11-04; 40 frames of 545 in tools/dev/scratch-2026-11-04-pc/seapan.py's swing,
        /// none with it stopped; TODO item 19). The cause, found after: Natural Light's weather veil reckoned the sky from the
        /// camera's look of the frame before and left a strip at the horizon unveiled, Scatterer's sea in it (mended there,
        /// Veil.cs, Turned: none with Scatterer's sea drawn). Kept stopped as chosen: Scatterer's sea is not drawn for nothing
        /// under ours. Tried on 2026-10-18, the whole picture was black while it was stopped (Scatterer's scattering set up for a
        /// world with its sea); on 2026-11-05 on Direct3D, with Scatterer's present build, the picture whole. Made again whenever
        /// this sea is not drawn (Back). Off: drawn with nothing showing, as before (Sea.StopScatterer "off" in the development
        /// build). On Direct3D only: see StopsHere.)
        /// </summary>
        internal static bool Stopping = true;
        /// <summary>(Development build: stopped on OpenGL too, as from 2026-11-05 to 11-07: Sea.StopScatterer "always".)</summary>
        internal static bool EvenOnOpenGL;
        /// <summary>
        /// (Whether Scatterer's sea is stopped on this graphics system: on Direct3D 11 alone, where the picture was seen whole with it
        /// stopped (2026-11-05). On OpenGL, the Mac's and the PC's started with -force-glcore, the whole picture is black while it is
        /// stopped, as it was on 2026-10-18: found again 2026-11-07 on the PC, every view black once the copy with it stopped by
        /// default was running, the pad's picture back at once with it running (Sea.StopScatterer "off"), black again with "always".
        /// There it is left running, drawn with nothing showing, as until 2026-11-05: the blue band it was stopped for was Natural
        /// Light's veil, mended there.)
        /// </summary>
        internal static bool StopsHere => Stopping && (EvenOnOpenGL || !OnRetooled && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11);
        /// <summary>
        /// (Since 0.4.2.) KSP Retooled, the game on a newer Unity: Scatterer's sea is left running there, drawn with nothing showing, as on
        /// OpenGL. Stopped as a flight began with the game's own upscaling on (DLSS), the whole picture was black but for the game's
        /// buttons, from the see-through things on, until this sea was switched off (a player's report of 2026-12-29).
        /// </summary>
        internal static bool OnRetooled = Versioning.version_major == 1 && Versioning.version_minor >= 13;

        public static void Away(CelestialBody body)
        {
            // ---- the game's own sea: which spheres it is on this world (their pieces are seen to as each camera sets out: Put)
            stockSeas.Clear();
            if (body != null && body.pqsController != null)
            {
                PQS[] seas = body.pqsController.ChildSpheres;
                if (seas != null) for (int n = 0; n < seas.Length; n++) if (seas[n] != null) stockSeas.Add(seas[n]);
            }
            if (!stockHooked) { Camera.onPreCull += Put; stockHooked = true; }
            if (Time.unscaledTime - looked < 1f) return;
            looked = Time.unscaledTime;
            if (!scattererSought)
            {
                scattererSought = true;
                foreach (AssemblyLoader.LoadedAssembly a in AssemblyLoader.loadedAssemblies)
                {
                    Type t = a.assembly != null ? a.assembly.GetType("Scatterer.OceanNode", false) : null;
                    if (t != null)
                    {
                        scatterers = t; scatterersMaterial = t.GetField("m_oceanMaterial", Any);
                        scatterersUnder = t.GetField("underwaterMode", Any); scatterersIs = t.GetField("isUnderwater", Any);
                        scatterersToggle = t.GetMethod("toggleUnderwaterMode", Any, null, Type.EmptyTypes, null);
                        try
                        {
                            Assembly s = a.assembly;
                            Type manager = s.GetType("Scatterer.ProlandManager", false), main = s.GetType("Scatterer.Scatterer", false), sky = s.GetType("Scatterer.SkyNode", false);
                            scatterFft = s.GetType("Scatterer.OceanFFTgpu", false); scatterCaps = s.GetType("Scatterer.OceanWhiteCaps", false);
                            nodeManager = t.GetField("prolandManager", Any);
                            if (manager != null)
                            {
                                nodeInit = t.GetMethod("Init", Any, null, new[] { manager }, null);
                                managerOcean = manager.GetField("oceanNode", Any); managerBody = manager.GetField("parentCelestialBody", Any);
                                managerSky = manager.GetMethod("GetSkyNode", Any, null, Type.EmptyTypes, null);
                            }
                            if (sky != null) skyOceanUniforms = sky.GetMethod("InitOceanMaterialUniforms", Any, null, Type.EmptyTypes, null);
                            if (main != null)
                            {
                                scattererInstance = main.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                                scattererSettings = main.GetField("mainSettings", Any); scattererCamera = main.GetField("scaledSpaceCamera", Any);
                            }
                            if (scattererSettings != null) settingsFoam = scattererSettings.FieldType.GetField("oceanFoam", Any);
                            canStop = nodeManager != null && nodeInit != null && managerOcean != null && managerBody != null && managerSky != null
                                      && scattererInstance != null && scattererSettings != null && scattererCamera != null && scatterFft != null && scatterCaps != null
                                      && typeof(Component).IsAssignableFrom(manager);
                        }
                        catch (Exception) { canStop = false; }
                        if (!canStop) Debug.Log("[Natural Ocean] this Scatterer's sea is not as known: it is left running, drawn with nothing of it showing");
                    }
                }
            }
            // (Scatterer's seas are looked for through the whole scene, which takes milliseconds: 4.4 at the pad with everything
            // installed, a hitch once a second until 2026-10-18. So only when the world changes, then after 5, 10, 20 ... seconds
            // while none are found (Scatterer's sea switched off), and every five minutes once some are; between, the ones found
            // are kept (those gone dropped) and their materials read again, which is cheap.)
            // (Scatterer keeps each of its seas as a component of the scaled-space camera's object, "Camera ScaledSpace" (its code,
            // read by the rendering chat): looked at there every time, which costs next to nothing, and a sea made again, as EVE's
            // clouds being applied again makes it, is found within the second. Through the whole scene only where none is there.)
            onCamera.Clear();
            Camera scaled = scatterers != null && ScaledCamera.Instance != null ? ScaledCamera.Instance.cam : null;
            if (scaled != null) { try { scaled.GetComponents(scatterers, onCamera); } catch (Exception) { onCamera.Clear(); } }
            if (onCamera.Count > 0 && scatterersMaterial != null)
            {
                found.Clear();
                foreach (Component c in onCamera) if (c != null) found.Add(c);
                soughtOn = body; soughtBand = Band(body);
            }
            else if (scatterers != null && scatterersMaterial != null)
            {
                // (and at once wherever one found before has gone since, as all go when a scene is left: else a new scene's sea was
                // not looked for for up to five minutes, and was drawn all that while; and whenever the camera's height crosses a
                // power of two of kilometres, where Scatterer may make or drop its sea: eight times on the way to orbit)
                int had = found.Count;
                for (int i = found.Count - 1; i >= 0; i--) if (found[i] == null) found.RemoveAt(i);
                int band = Band(body);
                if (body != soughtOn || found.Count < had || band != soughtBand) seekEvery = 0f;
                bool again = Time.unscaledTime - soughtAt >= seekEvery;
                if (again)
                {
                    soughtOn = body; soughtAt = Time.unscaledTime; soughtBand = band; found.Clear();
                    foreach (UnityEngine.Object node in UnityEngine.Object.FindObjectsOfType(scatterers)) found.Add(node);
                    seekEvery = found.Count > 0 ? 300f : Mathf.Clamp(seekEvery * 2f, 5f, 300f);
                }
            }
            // ---- (since 0.3.0) Scatterer's sea on this world stopped, not only kept from showing (see the summary, Stop and Rebuild)
            leaving = false;
            // (A handler of the game's events must belong to something: the game asks its object for its type as it is added
            // (EventData's EvtDelegate), and a static method has none. Added as one, it threw on every call, and nothing below
            // was done: Scatterer's sea was left drawn in full where this one is, and the smoothing's half-pixel shifts decided
            // from frame to frame which of the two was in front, grey and blue in turn (the owner's report, 2026-10-18 20:04).
            // So an object of its own (Leaver), hooked once, in a try that cannot stop the rest.)
            if (!leavingHooked)
            {
                leavingHooked = true;
                try { leaver = new Leaver(); GameEvents.onGameSceneLoadRequested.Add(leaver.Heard); }
                catch (Exception e) { Debug.Log("[Natural Ocean] the scene's leaving is not heard (" + e.Message + "): Scatterer's sea may be made again as a scene is left"); }
            }
            if (canStop && (!StopsHere || Sea.Test == 62f)) MakeAgain();
            else if (canStop && Time.unscaledTime - madeAgainAt > 10f)
                for (int i = found.Count - 1; i >= 0; i--) if (Stop(found[i], body)) found.RemoveAt(i);
            foreach (object manager in stopped) if (manager != null) Haze(manager, false);
            faded.Clear(); nodes.Clear();
            if (scatterers != null && scatterersMaterial != null)
                foreach (UnityEngine.Object node in found)
                {
                    try { if (scatterersMaterial.GetValue(node) is Material m && m != null && m.HasProperty("_PlanetOpacity")) { faded.Add(m); nodes.Add(node); } }
                    catch (Exception) { }
                }
            if (faded.Count > 0 && !hooked) { Camera.onPreRender += Fade; hooked = true; }
            Report = (kept.Count > 0 ? kept.Count + " pieces of the game's sea kept from being drawn; " : "") + (scatterers == null ? "no Scatterer" : faded.Count + " of Scatterer's seas drawn with nothing showing, " + stopped.Count + " stopped")
                     + (StopsHere ? " (stopping " + (canStop ? "can be done" : "cannot be done") + "; last try: " + StopSaid + ")" : Stopping ? " (left running on this graphics system: stopped on Direct3D only)" : "");
        }

        sealed class Leaver { public void Heard(GameScenes to) => leaving = true; }
        /// <summary>(What the last try to stop one of Scatterer's seas found, for the readout.)</summary>
        internal static string StopSaid = "not tried";
        static Leaver leaver;

        /// <summary>
        /// (Since 0.3.0.) One of Scatterer's seas, on this world, stopped: its manager told it has none, which it is ready for (a
        /// world without a sea has none), and the sea itself destroyed, which runs its own taking down (its textures, meshes,
        /// materials, its caustics and its hooks), as Scatterer does when a scene is left (true if it was).
        /// </summary>
        static bool Stop(UnityEngine.Object node, CelestialBody body)
        {
            try
            {
                var sea = node as Component;
                if (sea == null) { StopSaid = "not a component"; return false; }
                // (its manager, ProlandManager, is a plain object of Scatterer's, not a component: taken as one, it was never found)
                object manager = nodeManager.GetValue(sea);
                if (manager == null) { StopSaid = "it has no manager"; return false; }
                if (!ReferenceEquals(managerOcean.GetValue(manager), sea)) { StopSaid = "its manager's sea is " + (managerOcean.GetValue(manager)?.GetType().FullName ?? "nothing"); return false; }
                if (!(managerBody.GetValue(manager) is CelestialBody on) || on != body) { StopSaid = "another world's"; return false; }
                StopSaid = "stopped";
                managerOcean.SetValue(manager, null);
                UnityEngine.Object.Destroy(sea);
                if (!stopped.Contains(manager)) stopped.Add(manager);
                Haze(manager, false);
                return true;
            }
            catch (Exception e)
            {
                canStop = false;
                Debug.Log("[Natural Ocean] Scatterer's sea could not be stopped (" + e.Message + "): it is left running, drawn with nothing of it showing");
                return false;
            }
        }

        /// <summary>
        /// Scatterer's haze over a world told whether that world has a sea of Scatterer's. Its haze is laid on by a copy of the picture
        /// and one of how far off everything is. Over a world with a sea both are the ones the sea makes as it is drawn (Scatterer's
        /// OceanCommandBuffer); over one without, the haze makes the first itself and takes the camera's own depths. With the sea
        /// stopped and the haze not told, there was nothing for it to read: on Direct3D the land had no haze at all, hills 40 km off
        /// as clear and dark as near ones, beside clouds that had it (from 2026-11-05 to 2026-12-24); on OpenGL the whole picture
        /// was black. It is told by the two things Scatterer itself sets as it makes the haze, its material's keyword and its drawer's
        /// own mark, and what the drawer has made for each camera is made again. Seen to once a second (Scatterer sets the keyword anew when the card has lost its pictures).
        /// </summary>
        static void Haze(object manager, bool sea)
        {
            try
            {
                object sky = managerSky.Invoke(manager, null);
                object held = sky?.GetType().GetField("localScatteringContainer", Any)?.GetValue(sky);
                if (held == null) return;
                if (held.GetType().GetField("material", Any)?.GetValue(held) is Material m && m != null && m.IsKeywordEnabled("CUSTOM_OCEAN_ON") != sea)
                {
                    m.EnableKeyword(sea ? "CUSTOM_OCEAN_ON" : "CUSTOM_OCEAN_OFF"); m.DisableKeyword(sea ? "CUSTOM_OCEAN_OFF" : "CUSTOM_OCEAN_ON");
                    m.SetInt("_ZwriteVariable", sea ? 1 : 0);
                }
                object drawer = held.GetType().GetField("screenSpaceScattering", Any)?.GetValue(held);
                FieldInfo mark = drawer?.GetType().GetField("hasOcean", Any);
                if (mark == null || (bool)mark.GetValue(drawer) == sea) return;
                mark.SetValue(drawer, sea);
                // (what it has made for each camera was made for the other case: taken away, and made again as the camera next draws)
                if (drawer.GetType().GetField("cameraToScatteringCommandBuffer", Any)?.GetValue(drawer) is System.Collections.IDictionary each)
                {
                    foreach (object one in each.Values) if (one is UnityEngine.Object o && o != null) UnityEngine.Object.DestroyImmediate(o);
                    each.Clear();
                }
            }
            catch (Exception e) { if (!hazeSaid) { hazeSaid = true; Debug.Log("[Natural Ocean] Scatterer's haze could not be told whether there is a sea (" + e.Message + ")"); } }
        }
        static bool hazeSaid;
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        /// <summary>
        /// (Since 0.3.0.) The seas stopped, made again as Scatterer makes them (its manager's own way: a sea of the kind its settings
        /// say, foam or not, on the scaled-space camera's object, set up for the manager, and the sky's uniforms for the sea set again),
        /// unless the scene is being left, when Scatterer is taking everything down anyway.
        /// </summary>
        static void MakeAgain()
        {
            if (stopped.Count == 0) return;
            if (!leaving)
                foreach (object manager in stopped)
                {
                    try
                    {
                        if (manager == null || managerOcean.GetValue(manager) != null) continue;
                        object scatterer = scattererInstance.GetValue(null, null);
                        var cam = scatterer != null ? scattererCamera.GetValue(scatterer) as Camera : null;
                        if (cam == null) continue;
                        object settings = scattererSettings.GetValue(scatterer);
                        bool foam = settings == null || settingsFoam == null || (bool)settingsFoam.GetValue(settings);
                        Component sea = cam.gameObject.AddComponent(foam ? scatterCaps : scatterFft);
                        managerOcean.SetValue(manager, sea);
                        nodeInit.Invoke(sea, new object[] { manager });
                        object sky = managerSky.Invoke(manager, null);
                        if (sky != null && skyOceanUniforms != null) skyOceanUniforms.Invoke(sky, null);
                        Haze(manager, true);
                        madeAgainAt = Time.unscaledTime;
                    }
                    catch (Exception e) { Debug.Log("[Natural Ocean] Scatterer's sea could not be made again (" + e.Message + ")"); }
                }
            stopped.Clear();
        }

        /// <summary>Which power of two of kilometres the camera's height is in (0 below 1 km).</summary>
        static int Band(CelestialBody body)
        {
            Camera eye = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
            if (body == null || eye == null) return 0;
            double high = body.GetAltitude(eye.transform.position) / 1000.0;
            return high < 1.0 ? 0 : 1 + (int)Math.Floor(Math.Log(high, 2.0));
        }

        /// <summary>
        /// The game's own sea kept from being drawn: every piece of it, as each camera that could see it sets out, when the
        /// game has made, cut up and joined its pieces for the frame.
        ///
        /// The pieces are found as the game itself keeps them: a tree of squares, each cut into four as the camera nears.
        /// They were first looked for among the things under the sea's own object, and their renderers switched off once a
        /// second. On Windows without Scatterer (2026-10-11) that found the pieces the scene began with and no others: the
        /// pieces the game makes as the camera moves are kept under another object altogether ("PQStorage"), and the game's
        /// sea was drawn through ours wherever ours stood lower, in sheets along the swell, edged white (our sea took it for
        /// a bottom a hand's breadth down). And a piece switched off is switched on again by the game when it next comes
        /// into view. So each piece's renderer is told not to draw (which the game never touches), every frame.
        ///
        /// The game keeps its pieces in one store for every sphere of every world, and a piece that leaves the sea may be
        /// the land's next: so what is kept from being drawn is remembered, and whatever is no longer a piece of the sea is
        /// let go at once.
        /// </summary>
        static void Put(Camera cam)
        {
            // (the game's sea is on the layer for water, the fifth: a camera that leaves that out has nothing of it to draw)
            if (cam == null || (cam.cullingMask & (1 << 4)) == 0 || stockSeas.Count == 0) return;
            keptNow.Clear();
            for (int n = 0; n < stockSeas.Count; n++)
            {
                PQS sea = stockSeas[n];
                if (sea == null || sea.quads == null) continue;
                for (int k = 0; k < sea.quads.Length; k++) PutAway(sea, sea.quads[k], 0);
            }
            foreach (MeshRenderer r in kept) if (r != null && !keptNow.Contains(r)) r.forceRenderingOff = false;
            HashSet<MeshRenderer> was = kept; kept = keptNow; keptNow = was;
        }

        static void PutAway(PQS sea, PQ piece, int deep)
        {
            // (a piece's four parts are only its own while it is cut up: afterwards they go back to the store)
            if (piece == null || piece.sphereRoot != sea || deep > 32) return;
            MeshRenderer r = piece.meshRenderer;
            if (r != null) { if (!r.forceRenderingOff) r.forceRenderingOff = true; keptNow.Add(r); }
            PQ[] parts = piece.isSubdivided ? piece.subNodes : null;
            if (parts != null) for (int k = 0; k < parts.Length; k++) PutAway(sea, parts[k], deep + 1);
        }

        /// <summary>
        /// Scatterer's own picture of being under water, kept off. Below its sea's level Scatterer turns the whole picture
        /// over: its haze of the air goes, a green-blue fog by distance comes over everything, the sun is dimmed. Whole
        /// picture or none, by where the middle of the camera is: with the water's surface across the glass the sky above
        /// the line came out green. The lens's own pass (Sea.Lens) lays the water where the glass is wet, and only there; so
        /// each frame, after Scatterer has decided, its switch is thrown back by its own means (the same method it throws it
        /// with), and it throws it again the next frame, and so on while the camera is under. None of its settings is
        /// touched, and with this sea off it goes on as it would.
        /// </summary>
        public static void Dry()
        {
            if (scatterersToggle == null || scatterersUnder == null) return;
            for (int n = 0; n < nodes.Count; n++)
            {
                UnityEngine.Object node = nodes[n];
                if (node == null) continue;
                try
                {
                    if ((bool)scatterersUnder.GetValue(node)) scatterersToggle.Invoke(node, null);
                    if (scatterersIs != null && (bool)scatterersIs.GetValue(node)) scatterersIs.SetValue(node, false);
                }
                catch (Exception) { }
            }
        }

        static void Fade(Camera cam)
        {
            for (int n = 0; n < faded.Count; n++)
            {
                Material m = faded[n];
                if (m == null) continue;
                m.SetFloat("_PlanetOpacity", 0f);
                m.SetInt("_ZwriteVariable", 0);
            }
        }

#if DEV
        /// <summary>(Development build: the game's own sea as it stands this moment: its spheres, their pieces, and how many of the pieces' renderers are on.)</summary>
        public static string Look()
        {
            var b = new System.Text.StringBuilder();
            CelestialBody body = FlightGlobals.currentMainBody;
            if (body == null || body.pqsController == null) return "no planet";
            foreach (PQS child in body.pqsController.ChildSpheres)
            {
                if (child == null) continue;
                MeshRenderer[] all = child.GetComponentsInChildren<MeshRenderer>(true);
                b.Append(child.name).Append(": ").Append(child.isActiveAndEnabled ? "on" : "off").Append(", ").Append(all.Length).Append(" renderers under its own object")
                 .Append("; material ").Append(child.surfaceMaterial != null ? child.surfaceMaterial.name + " (" + (child.surfaceMaterial.shader != null ? child.surfaceMaterial.shader.name : "no shader") + ")" : "none").Append("\n");
            }
            b.Append("pieces kept from being drawn: ").Append(kept.Count).Append("\n");
            // (and every renderer in the scene that is on, is named like a sea and is not kept from being drawn, whoever it belongs to)
            int others = 0, drawn = 0;
            foreach (Renderer r in UnityEngine.Object.FindObjectsOfType<Renderer>())
            {
                if (r == null || !r.enabled || r.name.IndexOf("cean", StringComparison.OrdinalIgnoreCase) < 0) continue;
                others++;
                if (r.forceRenderingOff) continue;
                if (drawn++ >= 4) continue;
                b.Append("drawn: ").Append(r.name).Append(" (").Append(r.GetType().Name).Append(", layer ").Append(r.gameObject.layer).Append(", material ").Append(r.sharedMaterial != null ? r.sharedMaterial.name + " / " + (r.sharedMaterial.shader != null ? r.sharedMaterial.shader.name : "?") : "none").Append("), under");
                for (Transform t = r.transform.parent; t != null; t = t.parent) b.Append(" < ").Append(t.name);
                b.Append("\n");
            }
            b.Append(others).Append(" renderers named like a sea are switched on, ").Append(drawn).Append(" of them drawn");
            return b.ToString();
        }
#endif

        public static void Back()
        {
            if (stockHooked) { Camera.onPreCull -= Put; stockHooked = false; }
            foreach (MeshRenderer r in kept) if (r != null) r.forceRenderingOff = false;
            kept.Clear(); keptNow.Clear(); stockSeas.Clear();
            // (Scatterer sets both numbers again for every camera: nothing to put back but the hook)
            if (hooked) { Camera.onPreRender -= Fade; hooked = false; }
            faded.Clear(); nodes.Clear();
            if (canStop) MakeAgain();
            looked = -10f;
        }
    }
}
