using System.Runtime.CompilerServices;
using UnityEngine;
using Drova_Modding_API.Access;
using Drova_Modding_API.GlobalFields;
using Drova_Modding_API.Patches;
using Drova_Modding_API.Register;
using Drova_Modding_API.Systems;
using Drova_Modding_API.Systems.GlobalVars;
using Drova_Modding_API.Systems.Dialogues.Store;
using Drova_Modding_API.Systems.Routines.Store;
using Drova_Modding_API.Systems.Loot;
using Drova_Modding_API.Systems.ModdingUI;
using Drova_Modding_API.Systems.Items;
using Drova_Modding_API.Systems.MapEditor;
using Drova_Modding_API.Systems.Quests;
using Drova_Modding_API.Systems.Spawning;
using MelonLoader;
using Drova_Modding_API.Systems.Networking.Impl;
using UnityEngine.SceneManagement;

#if DEBUG
using Drova_Modding_API.Systems.Networking.Diagnostics;
using UnityEngine.InputSystem;
#endif

[assembly: MelonInfo(typeof(Drova_Modding_API.Core), "Drova Modding API", "0.11.0", "Drova Modding")]
[assembly: MelonGame("Just2D", "Drova")]
[assembly: VerifyLoaderVersion(0, 7, 3, true)]
[assembly: MelonPriority(-1)]
// Only lets the optional Voice Tester see the API's internals.
[assembly: InternalsVisibleTo("Drova_Modding_API_VoiceTester")]
namespace Drova_Modding_API
{
    /**
     * The core class of the Drova Modding API.
     */
    public class Core : MelonMod
    {
        internal static string? AssemblyLocation;
        /// <summary>The API melon's Harmony instance, for lazily applied hooks.</summary>
        internal static HarmonyLib.Harmony SharedHarmony = null!;
        internal bool InMainMenu;
#if DEBUG
        private bool _registeredLogCallback;
        private readonly InputAction _consoleAction = new("Console", InputActionType.Button, "<Keyboard>/backquote");
#endif

        /// <summary>MelonLoader creates every melon before it applies the patches of the first one.</summary>
        static Core()
        {
            StubSafeDetours.Install();
        }

        /// <inheritdoc/>
        public override void OnInitializeMelon()
        {
            base.OnInitializeMelon();
            SharedHarmony = HarmonyInstance;
            MainThreadDispatcher.Initialize();
            NetworkSystem.Initialize();
#if DEBUG
            _consoleAction.Enable();
#endif
            SystemInit.RegisterStores();
            GameEvents.Initialize(HarmonyInstance);
            LootAccess.Initialize(HarmonyInstance);
            AutoLoot.Initialize();
            InventoryAccess.Initialize(HarmonyInstance);
            InventorySearchBox.Initialize();
            WorldIndexAccess.Initialize();
            QuestSystem.Initialize(HarmonyInstance);
            MapStamps.Initialize(HarmonyInstance);
            ModdingTools.Initialize();
            Systems.Testing.LaunchProfile.Initialize(HarmonyInstance);
#if DEBUG
            Systems.Testing.TestAgent.Initialize(HarmonyInstance);
            Systems.Routines.Editor.RoutineTestCommands.Register();
            QuestShowcaseBuilder.Register();
            BuiltInModdingTools.Register();
            Systems.Testing.TestAgent.RegisterCommand("export_dialogues", _ => Systems.Audio.Dialogue.CreateTTSDialogueFile.Export() + " lines");
            Systems.Testing.TestAgent.RegisterCommand("voice", guid =>
                Il2CppDrova.EntityGameHandler.TryGet(out Il2CppDrova.EntityGameHandler handler) && handler.GetActorFromGuid(guid.Trim()) is { } actor
                    ? Systems.Audio.DefaultDialogueAudioConnector.VoiceName(actor.DialogueModule.GetDialogueActor().Cast<Il2CppNodeCanvas.DialogueTrees.IDialogueActor>()) ?? "none"
                    : "not loaded");
#endif
            OptionMenuAccess.Instance.OnOptionMenuClose += () =>
            {
                if (!InMainMenu) InputActionRegister.Instance.EnableGameplayActions();
                InputActionRegister.Instance.SaveActions();
            };
            OptionMenuAccess.Instance.OnOptionMenuOpen += () =>
            {
                InputActionRegister.Instance.DisableGameplayActions();
            };

        }

        /// <inheritdoc/>
        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            base.OnSceneWasLoaded(buildIndex, sceneName);
#if DEBUG
            Systems.Testing.TestAgent.OnSceneLoaded(sceneName);
#endif

            // Streamed chunk scenes load continuously, so this must stay cheap.
            SceneStreamAccess.NotifySceneLoaded(sceneName);

            if (sceneName == SceneNames.MainMenu)
            {

                // Retrigger it to make sure that the close call is registered
                OptionMenuAccess.OnOptionClose();
                ModdingUI.RegisterLocalization();
                ToastAccess.ReadSettings();
                LocalizationAccess.CreateLocalizationEntriesFromFolder();
                CustomGVarStore.LoadIntoDatabaseOnce();
                CustomItemSystem.Reload();
                QuestSystem.LoadDefinitions();
                ExternalEntityInfoRegistry.Initialize();
                DialogueStore.PatchAllSavedDialogues();
                BehaviourTreeStore.RepatchAllSavedBehaviourTrees();
                RoutineOverrideStore.Load();
#if DEBUG
                if (!_registeredLogCallback)
                {
                    Application.add_logMessageReceivedThreaded(new Action<string, string, LogType>(Application_logMessageReceived));
                    Application.SetStackTraceLogType(LogType.Exception, StackTraceLogType.Full);
                    Application.SetStackTraceLogType(LogType.Error, StackTraceLogType.Full);
                    _registeredLogCallback = true;
                }
                Il2CppDrova.CheatGameHandler? cheats = ProviderAccess.GetCheatGameHandler();
                if (cheats != null) cheats.EnableCheatMode(true);
                MainMenuModdingUI.Init();
#endif
                InputActionRegister.Instance.DisableGameplayActions();
                InMainMenu = true;
            }
            if (sceneName == SceneNames.GameplayMain)
            {
                // Retrigger it to make sure that the close call is registered
                OptionMenuAccess.OnOptionClose();
                SystemInit.GameplayInit();
                InputActionRegister.Instance.EnableGameplayActions();
                InMainMenu = false;
            }
            if (sceneName == SceneNames.AILogic)
            {
                SystemInit.AiLogicInit(SceneManager.GetSceneByName(sceneName));
            }
            if (sceneName == SceneNames.Actor)
            {
                SystemInit.ActorInit(SceneManager.GetSceneByName(sceneName));
            }

            CheatMenuAccess.NotifySceneLoaded();
        }

        /// <inheritdoc/>
        public override void OnSceneWasUnloaded(int buildIndex, string sceneName)
        {
            base.OnSceneWasUnloaded(buildIndex, sceneName);
            SceneStreamAccess.NotifySceneUnloaded(sceneName);
        }

        /// <inheritdoc/>
        public override void OnLateInitializeMelon()
        {
            base.OnLateInitializeMelon();
            AssemblyLocation = MelonAssembly.Location;
            GameObject gameObject = new("ModdingAPIRegister");
            gameObject.AddComponent<InputActionRegister>();
            UnityEngine.Object.DontDestroyOnLoad(gameObject);
            ModdingUI.RegisterModdingUI();
#if DEBUG
            NetworkStatsView.Initialize();
#endif
        }
        
        /// <inheritdoc/>
        public override void OnUpdate()
        {
            base.OnUpdate();
            MainThreadDispatcher.Drain();
            GVarConditions.Tick();
            Systems.Routines.RoutineSystem.Tick();
            MapLayoutSystem.Tick();
            AutoLoot.Tick();
            NetworkSystem.Poll();
#if DEBUG
            Systems.Testing.TestAgent.Update();
            if (_consoleAction.WasReleasedThisFrame())
            {
                var cheatHandler = ProviderAccess.GetCheatGameHandler();
                if (cheatHandler == null) return;
                cheatHandler.EnableCheatMode(!cheatHandler.IsCheatModeEnabled);
            }
#endif
        }

        /// <inheritdoc/>
        public override void OnGUI()
        {
            base.OnGUI();
#if DEBUG
            Systems.Testing.TestAgent.KeepCursorFree();
            if (Systems.Testing.TestGuiInput.TryReplay(DrawWindows))
            {
                return;
            }
#endif
            DrawWindows();
        }

        private static void DrawWindows()
        {
            ToastAccess.Draw();
#if DEBUG
            MapEditorWindow.Draw();
            Systems.Spawning.CreaturePlacerWindow.Draw();
#endif
            ModdingTools.Draw();
        }

        /// <inheritdoc/>
        public override void OnDeinitializeMelon()
        {
            base.OnDeinitializeMelon();
            NetworkSystem.Shutdown();
        }

#if DEBUG
        private static void Application_logMessageReceived(string condition, string stackTrace, LogType type)
        {
            MelonLogger.Msg($"[{type}] {condition} - {stackTrace}");
        }
#endif
    }
}
