using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Modding;
using UnityEngine;
using Object = UnityEngine.Object;

public sealed class WireProbeMod : Mod {
    private static MonoMod.RuntimeDetour.Hook settingsGuard;
    public override string GetVersion() => "wire-test";
    public override void Initialize() {
        if (Environment.GetEnvironmentVariable("HC_WIRE_DIRECTORY") == null) return;
        settingsGuard = new MonoMod.RuntimeDetour.Hook(typeof(Mod).GetMethod("SaveGlobalSettings", WireProbe.Access),
            new Action<Action<Mod>, Mod>((original, mod) => { }));
        On.GameManager.SaveGame += (orig, gm) => { };
        On.GameManager.SaveGame_Action1 += (orig, gm, callback) => callback?.Invoke(true);
        On.GameManager.SaveGame_int_Action1 += (orig, gm, slot, callback) => callback?.Invoke(true);
        On.GameManager.LoadFirstScene += (orig, gm) => NextFrame(orig(gm));
        On.HeroController.EnterScene += (orig, hero, gate, delay) => NextFrame(orig(hero, gate, delay));
        var obj = new GameObject("HC wire probe"); Object.DontDestroyOnLoad(obj); obj.AddComponent<WireProbe>();
    }
    private static IEnumerator NextFrame(IEnumerator routine) {
        while (routine.MoveNext()) yield return routine.Current is WaitForEndOfFrame ? null : routine.Current;
    }
}

public sealed class WireProbe : MonoBehaviour {
    internal const BindingFlags Access = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private string root, role;
    private bool host;
    private object client, runtime;
    private static readonly MethodInfo LookForInput = typeof(HeroController).GetMethod("LookForInput", Access);
    private string FileFor(string name) => Path.Combine(root, name);
    private void Mark(string text) => File.AppendAllText(FileFor(role + ".log"), DateTime.UtcNow.ToString("O") + " " + text + "\n");
    private void Flag(string name) => File.WriteAllText(FileFor(name), DateTime.UtcNow.ToString("O"));
    private bool Has(string name) => File.Exists(FileFor(name));
    private static object Field(object obj, string name) { if(obj == null) throw new Exception("Null receiver of field " + name); var fi = obj.GetType().GetField(name, Access); if(fi == null) throw new Exception("Missing field " + obj.GetType().FullName + "." + name); return fi.GetValue(obj); }
    private static object Get(object obj, string name) { var p = obj.GetType().GetProperty(name, Access); if (p == null) throw new Exception("Missing property " + obj.GetType().FullName + "." + name); return p.GetValue(obj); }
    private static void Set(object obj, string name, object value) => obj.GetType().GetField(name, Access).SetValue(obj, value);
    private static object Call(object obj, string name, params object[] args) => obj.GetType().GetMethod(name, Access).Invoke(obj, args);
    private static bool Inside(string scene) => HeroController.instance != null && HeroController.instance.isHeroInPosition &&
        GameManager.instance != null && !GameManager.instance.IsInSceneTransition && GameManager.instance.sceneName == scene &&
        HeroController.instance.transitionState == GlobalEnums.HeroTransitionState.WAITING_TO_TRANSITION;
    private IEnumerator Until(Func<bool> predicate, string step, float seconds = 40) {
        float deadline = Time.realtimeSinceStartup + seconds;
        while (!predicate() && Time.realtimeSinceStartup < deadline) yield return null;
        if (!predicate()) throw new Exception("Timed out: " + step);
        Mark(step);
    }
    private IEnumerator Start() {
        root = Environment.GetEnvironmentVariable("HC_WIRE_DIRECTORY"); role = Environment.GetEnvironmentVariable("HC_WIRE_ROLE"); host = role == "host";
        Application.runInBackground = true; QualitySettings.vSyncCount = 0; Application.targetFrameRate = 60; AudioListener.volume = 0;
        Mark("probe loaded game=" + Application.version + " unity=" + Application.unityVersion);
        var stack = new System.Collections.Generic.Stack<IEnumerator>(); stack.Push(Run());
        while (stack.Count > 0) {
            object current = null;
            try {
                if (!stack.Peek().MoveNext()) { stack.Pop(); continue; }
                current = stack.Peek().Current;
                if (current is IEnumerator sub) { stack.Push(sub); continue; }
            } catch (Exception error) { Mark(error.ToString()); Flag(role + ".failed"); yield break; }
            yield return current;
        }
    }
    private IEnumerator Run() {
        yield return Until(() => GameManager.instance != null && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Menu_Title" && ModHooks.GetMod("HKMP") != null && Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None).Any(x => x != null && x.GetType().FullName == "HollowConnect.CoopRuntime"), "mod and title ready");
        var engine = Field(ModHooks.GetMod("HKMP"), "_gameManager");
        client = Field(engine, "ClientManager");
        var core = ModHooks.GetMod("HollowConnect");
        runtime = Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None).FirstOrDefault(x => x != null && x.GetType().FullName == "HollowConnect.CoopRuntime");
        if (runtime == null) throw new Exception("HollowConnect runtime missing (mod=" + core + ")");
        var settings = Field(client, "_modSettings");
        var authKey = client.GetType().Assembly.GetType("Hkmp.Util.AuthUtil").GetMethod("GenerateAuthKey", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Invoke(null, null);
        var auth = settings.GetType().GetProperty("AuthKey", Access);
        if (auth == null) Set(settings, "AuthKey", authKey); else auth.SetValue(settings, authKey);
        var data = PlayerData.instance;
        data.SetString("respawnScene", "Town"); data.SetString("respawnMarkerName", "RestBench"); data.SetInt("respawnType", 1);
        data.SetBool("visitedDirtmouth", true);
        GameManager.instance.profileID = 99;
        GameManager.instance.StartCoroutine(GameManager.instance.RunContinueGame());
        yield return Until(() => Inside("Town"), "Town ready");
        GameManager.instance.BeginSceneTransition(new GameManager.SceneLoadInfo {
            SceneName = "Crossroads_01", EntryGateName = "left1", Visualization = GameManager.SceneLoadVisualizations.Default,
            WaitForSceneTransitionCameraFade = true
        });
        yield return Until(() => Inside("Crossroads_01"), "Crossroads_01 ready");
        var hero = HeroController.instance;
        hero.takeNoDamage = true;
        Mark("origin=" + hero.transform.position);
        int port = int.Parse(Environment.GetEnvironmentVariable("HC_WIRE_FRONT"));
        if (host) {
            Call(Field(engine, "ServerManager"), "Start", int.Parse(Environment.GetEnvironmentVariable("HC_WIRE_TARGET")), false);
            Flag("server.started");
        } else yield return Until(() => Has("guest.release"), "guest release");
        Set(client, "_autoConnect", true);
        Call(client, "Connect", "127.0.0.1", port, "wire" + role);
        yield return Until(() => (bool)Get(runtime,"Connected"), "room connected");
        var manager = Field(client, "_entityManager");
        yield return Until(() => (bool)Get(manager,"IsSceneHostDetermined"), "scene authority decided");
        Mark("authority=" + Get(manager,"IsSceneHost"));
        Flag(role + ".ready");
        yield return Until(() => Has("shared.go"), "shared window released", 180);
        yield return Until(() => Has("move.go"), "movement window released", 135);
        if (host) {
            float start = Time.realtimeSinceStartup;
            float origin = hero.transform.position.x;
            float minX = origin;
            float maxX = origin;
            float direction = 0;
            // Inject input at the native HeroController input boundary used by HC smoke tests.
            float movementSeconds = int.Parse(Environment.GetEnvironmentVariable("HC_WIRE_WINDOW_SECONDS"));
            using (new MonoMod.RuntimeDetour.Hook(LookForInput,
                new Action<Action<HeroController>, HeroController>((original, controller) => {
                    original(controller);
                    if (controller.acceptingInput) controller.move_input = direction;
                }))) {
                while (Time.realtimeSinceStartup - start < movementSeconds + .1f && Inside("Crossroads_01")) {
                    float elapsed = Time.realtimeSinceStartup - start;
                    float x = hero.transform.position.x;
                    minX = Mathf.Min(minX, x);
                    maxX = Mathf.Max(maxX, x);
                    direction = elapsed % 3f < 1.35f ? (x < origin + 8f ? 1f : 0f) : (x > origin + 1f ? -1f : 0f);
                    yield return null;
                }
            }
            hero.move_input = 0f;
            Mark("movement range=" + (maxX - minX) + " minX=" + minX + " maxX=" + maxX + " current=" + hero.transform.position);
        }
        yield return Until(() => Has("run.finish"), "sample done", 135);
        Mark("FINAL scene=" + GameManager.instance.sceneName);
        Flag(role + ".done");
    }
}
