using Il2CppInterop.Runtime.InteropTypes.Fields;
using MelonLoader;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Drova_Modding_API.Register
{
    /// <summary>
    /// This class is used to register the input actions for mods.
    /// Gameplay actions are enabled ingame and disabled in the main menu and optionsmenu.
    /// </summary>
    [RegisterTypeInIl2Cpp]
    public class InputActionRegister : MonoBehaviour
    {
        /// <summary>
        /// The name of the gameplay action map
        /// </summary>
        public const string GAMEPLAY_ACTION_MAP_NAME = "gameplay";
        private static InputActionRegister _inputActionRegister = null!;
        internal static bool isMappingCurrently = false;

        /// <summary>
        /// The instance of the InputActionRegister.
        /// </summary>
        public static InputActionRegister Instance
        {
            get
            {
                return _inputActionRegister;
            }
        }
#pragma warning disable CS0649
        private readonly Il2CppReferenceField<InputActionAsset> _inputActionAsset;
#pragma warning restore CS0649
        private InputActionMap _gameplayMap = new(GAMEPLAY_ACTION_MAP_NAME);

        /**
         * Event that is called when the input actions are loaded.
         */
        public static event Action? OnInputActionsLoaded;

        /**
         * Constructor for the InputActionRegister.
         */
        public InputActionRegister(IntPtr ptr) : base(ptr) { }

        internal void Start()
        {
            _inputActionAsset.Value = ScriptableObject.CreateInstance<InputActionAsset>();
            _inputActionAsset.Value.AddActionMap(_gameplayMap);
            _inputActionRegister = this;
            LoadActions();
            OnInputActionsLoaded?.Invoke();
        }

        internal void SaveActions()
        {
            string json = _inputActionAsset.Value.ToJson();
            string rebindingsJson = _inputActionAsset.Value.Cast<IInputActionCollection2>().SaveBindingOverridesAsJson();
            try
            {
                string path = Utils.SavePath;
                Directory.CreateDirectory(path);
                string file = Path.Combine(path, "actions.json");
                string rebindingsFile = Path.Combine(path, "rebindings.json");
                File.WriteAllText(file, json);
                File.WriteAllText(rebindingsFile, rebindingsJson);
            }
            catch (Exception e)
            {
                MelonLogger.Error("Error saving actions: " + e);
            }
        }

        internal void LoadActions()
        {
            try
            {
                string path = Utils.SavePath;
                string file = Path.Combine(path, "actions.json");
                if (!File.Exists(file))
                {
                    return;
                }
                string json = File.ReadAllText(file);
                _inputActionAsset.Value.LoadFromJson(json);
                _gameplayMap = _inputActionAsset.Value.FindActionMap(GAMEPLAY_ACTION_MAP_NAME);

                string rebindingFile = Path.Combine(path, "rebindings.json");
                if (File.Exists(rebindingFile))
                {
                    string rebindingsJson = File.ReadAllText(rebindingFile);
                    _inputActionAsset.Value.Cast<IInputActionCollection2>().LoadBindingOverridesFromJson(rebindingsJson);
                }
            }
            catch (Exception e)
            {
                MelonLogger.Error("Error loading actions: " + e);
            }
        }

        /// <summary>
        /// Add a new action map to the input action asset
        /// </summary>
        public void RegisterInputActionMap(InputActionMap map)
        {
            if (map == null)
            {
                MelonLogger.Error("InputActionMap is null");
                return;
            }
            for (int i = 0; i < _inputActionAsset.Value.actionMaps.Count; i++)
            {
                if (_inputActionAsset.Value.actionMaps[i].name == map.name)
                {
                    MelonLogger.Msg("ActionMap already exists and will not be added");
                    return;
                }
            }
            _inputActionAsset.Value.AddActionMap(map);
        }

        /// <summary>
        /// Add a new action to the gameplay action map
        /// </summary>
        /// <param name="actionName">The unique name of your action</param>
        /// <returns>A <see cref="InputAction"/> or <c>null</c> when action name is null or the action already exists</returns>
        public InputAction? AddActionToGameplayMap(string actionName)
        {
            if (actionName == null)
            {
                MelonLogger.Error("Action name is null");
                return null;
            }
            for (int i = 0; i < _gameplayMap.actions.Count; i++)
            {
                if (_gameplayMap.actions[i].name == actionName)
                {
                    MelonLogger.Msg("Action already exists and will not be added");
                    return null;
                }
            }
            return _gameplayMap.AddAction(actionName);
        }

        /// <summary>
        /// Get an action by its name
        /// </summary>
        /// <param name="actionName">The unique name of the action</param>
        public InputAction this[string actionName]
        {
            get
            {
                return _gameplayMap[actionName];
            }
        }

        internal bool AreGameplayActionsEnabled => _gameplayMap.enabled;

        internal void EnableGameplayActions()
        {
            _gameplayMap.Enable();
        }

        internal void DisableGameplayActions()
        {
            _gameplayMap.Disable();
        }
    }
}
