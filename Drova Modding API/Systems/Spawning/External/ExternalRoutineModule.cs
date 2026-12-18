using Drova_Modding_API.Systems.Editor;
using Drova_Modding_API.Access;
using Drova_Modding_API.Converters;
using Drova_Modding_API.Systems.Quests;
using Drova_Modding_API.Systems.Routines.Store;
using Drova_Modding_API.Systems.Spawning.Modules;
using MelonLoader;
using System.Text.Json;
using UnityEngine;

namespace Drova_Modding_API.Systems.Spawning
{
    /// <summary>
    /// External module for configuring routine points in the NPC wizard.
    /// Supports both manual coordinate entry and freecam-based point picking.
    /// </summary>
    internal sealed class ExternalRoutineModule : IExternalNpcModule
    {
        public const string ModuleKey = "routine";
        private static GUIStyle? _hintLabelStyle;
        private static GUIStyle? _warningLabelStyle;
        private static GUIStyle? _errorLabelStyle;
        private RoutineEditorMode _editorMode = RoutineEditorMode.Manual;
        private RoutineEditorState _cachedState = new();
        private string _lastPayload = string.Empty;
        private string _serializedPayload = string.Empty;
        private string _manualPointXInput = "0";
        private string _manualPointYInput = "0";
        private bool _freecamActive;
        private static RoutinePointVisualizer? _visualizer;
        private bool _changedFromUpdate;
        private string? _graphHint;
        private int _target = -1;
        private static readonly string[] TimeNames = Enum.GetNames<Il2CppDrova.Routine.RoutineState>();
        
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            Converters = { new Vector2JsonConverter() }
        };


        public string Key => ModuleKey;
        public string DisplayName => "Routine";

        public string CreateDefaultPayload() => JsonSerializer.Serialize(new RoutineEditorState());

        public string DrawWizardUiAndSerialize(string payload)
        {
            SyncUiState(payload);
            FindOrCreateVisualizer();
            if (_visualizer != null) _visualizer.SetPoints([.. _cachedState.Points, .. _cachedState.Places.SelectMany(place => place.Points)], true);
            
            bool modeChanged = false;

            GUILayout.Label("Routine Configuration Mode");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Manual", GUILayout.Width(120f)))
            {
                if (_editorMode != RoutineEditorMode.Manual)
                {
                    _editorMode = RoutineEditorMode.Manual;
                    CleanupFreecam();
                    modeChanged = true;
                }
            }

            if (GUILayout.Button("Freecam Click", GUILayout.Width(120f)))
            {
                if (_editorMode != RoutineEditorMode.FreecamClick)
                {
                    _editorMode = RoutineEditorMode.FreecamClick;
                    modeChanged = true;
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);

            if (_editorMode == RoutineEditorMode.Manual)
            {
                DrawManualMode();
            }
            else
            {
                DrawFreecamClickMode();
            }

            GUILayout.Space(8f);
            _graphHint ??= "Routine graph (empty = shared). Saved: " + string.Join(", ", BehaviourTreeStore.GetSavedIds());
            GUILayout.Label(_graphHint, GetHintLabelStyle());
            string graphId = GUILayout.TextField(_cachedState.GraphId ?? string.Empty, GUILayout.Width(250f));
            if (graphId != (_cachedState.GraphId ?? string.Empty))
            {
                _cachedState.GraphId = graphId.Length == 0 ? null : graphId;
                modeChanged = true;
            }

            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Used at", GUILayout.Width(60f));
            modeChanged |= DrawTimes(_cachedState.Times);
            GUILayout.EndHorizontal();
            GUILayout.Label("No time ticked = every time of day that no other place without a condition names.", GetHintLabelStyle());
            GUILayout.Label($"Routine Points ({_cachedState.Points.Count})");
            GUILayout.Label("(Cyan circles show points on screen)", GetHintLabelStyle());

            if (_cachedState.Points.Count > 0)
            {
                GUILayout.BeginVertical("box");
                for (int i = 0; i < _cachedState.Points.Count; i++)
                {
                    Vector2 point = _cachedState.Points[i];
                    GUILayout.BeginHorizontal();
                    GUILayout.Label($"Point {i}: ({point.x:F2}, {point.y:F2})", GUILayout.ExpandWidth(true));
                    if (GUILayout.Button("X", GUILayout.Width(30f)))
                    {
                        _cachedState.Points.RemoveAt(i);
                        modeChanged = true;
                        break;
                    }
                    GUILayout.EndHorizontal();
                }
                GUILayout.EndVertical();

                if (GUILayout.Button("Clear All Points", GUILayout.Width(120f)))
                {
                    _cachedState.Points.Clear();
                    modeChanged = true;
                }
            }
            else
            {
                GUILayout.Label("No routine points added yet.");
            }

            modeChanged |= DrawPlaces();

            if (modeChanged)
            {
                _serializedPayload = JsonSerializer.Serialize(_cachedState, JsonOptions);
                _lastPayload = _serializedPayload;
            }

            return _serializedPayload;
        }

        /// <summary>
        /// The further places: each with its times of day, priority, one condition and points. New points go to the
        /// place chosen with "Add points here", or to the everyday routine above.
        /// </summary>
        private bool DrawPlaces()
        {
            bool changed = false;
            GUILayout.Space(8f);
            GUILayout.Label($"Further places ({_cachedState.Places.Count}): a night post, or a place used only while a quest runs");
            GUILayout.Label("The place with the highest priority that may run wins. The everyday routine has priority 0.", GetHintLabelStyle());

            for (int i = 0; i < _cachedState.Places.Count; i++)
            {
                RoutinePlaceOverride place = _cachedState.Places[i];
                place.Times ??= [];
                place.Conditions ??= [];
                GVarCondition condition = place.Conditions.Count > 0 ? place.Conditions[0] : new GVarCondition { Value = string.Empty };

                GUILayout.BeginVertical("box");
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Place {i + 1}", GUILayout.Width(60f));
                changed |= DrawTimes(place.Times);
                GUILayout.EndHorizontal();

                GUILayout.BeginHorizontal();
                GUILayout.Label("Priority", GUILayout.Width(60f));
                string priority = GUILayout.TextField(place.Priority.ToString(), GUILayout.Width(50f));
                int parsed = int.TryParse(priority, out int value) ? value : 0;
                GUILayout.Label("Only while", GUILayout.Width(70f));
                string list = GUILayout.TextField(condition.GVarList, GUILayout.Width(170f));
                string variable = GUILayout.TextField(condition.Var, GUILayout.Width(110f));
                GUILayout.Label("=", GUILayout.Width(12f));
                string expected = GUILayout.TextField(condition.Value, GUILayout.Width(110f));
                GUILayout.EndHorizontal();
                if (parsed != place.Priority || list != condition.GVarList || variable != condition.Var || expected != condition.Value)
                {
                    place.Priority = parsed;
                    condition.GVarList = list;
                    condition.Var = variable;
                    condition.Value = expected;
                    place.Conditions.Clear();
                    if (list.Length > 0 || variable.Length > 0 || expected.Length > 0) place.Conditions.Add(condition);
                    changed = true;
                }

                GUILayout.BeginHorizontal();
                GUILayout.Label(place.Points.Count == 0 ? "No points yet." : string.Join("  ", place.Points.Select(point => $"({point.x:F0}, {point.y:F0})")), GUILayout.ExpandWidth(true));
                if (GUILayout.Button(_target == i ? "> Adding points here" : "Add points here", GUILayout.Width(150f))) _target = _target == i ? -1 : i;
                if (GUILayout.Button("Clear", GUILayout.Width(50f)))
                {
                    place.Points.Clear();
                    changed = true;
                }
                bool remove = GUILayout.Button("X", GUILayout.Width(30f));
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();

                if (remove)
                {
                    _cachedState.Places.RemoveAt(i);
                    _target = -1;
                    return true;
                }
            }

            if (GUILayout.Button("Add place", GUILayout.Width(120f)))
            {
                _cachedState.Places.Add(new RoutinePlaceOverride());
                _target = _cachedState.Places.Count - 1;
                changed = true;
            }

            return changed;
        }

        private static bool DrawTimes(List<string> times)
        {
            bool changed = false;
            foreach (string time in TimeNames)
            {
                bool was = times.Contains(time);
                bool now = GUILayout.Toggle(was, time);
                if (now == was) continue;

                if (now) times.Add(time);
                else times.Remove(time);
                changed = true;
            }

            return changed;
        }

        private List<Vector2> TargetPoints()
            => _target >= 0 && _target < _cachedState.Places.Count ? _cachedState.Places[_target].Points : _cachedState.Points;

        private void DrawManualMode()
        {
            GUILayout.Label("Enter coordinates and click 'Add Point'");
            GUILayout.BeginHorizontal();
            GUILayout.Label("X:", GUILayout.Width(30f));
            _manualPointXInput = GUILayout.TextField(_manualPointXInput, GUILayout.Width(100f));
            GUILayout.Label("Y:", GUILayout.Width(30f));
            _manualPointYInput = GUILayout.TextField(_manualPointYInput, GUILayout.Width(100f));
            GUILayout.EndHorizontal();

            if (GUILayout.Button("Add Point", GUILayout.Width(100f)))
            {
                if (float.TryParse(_manualPointXInput, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x) &&
                    float.TryParse(_manualPointYInput, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float y))
                {
                    TargetPoints().Add(new Vector2(x, y));
                    _manualPointXInput = "0";
                    _manualPointYInput = "0";
                    _serializedPayload = JsonSerializer.Serialize(_cachedState, JsonOptions);
                    _lastPayload = _serializedPayload;
                }
                else
                {
                    GUILayout.Label("Invalid coordinates. Use numbers only.", GetErrorLabelStyle());
                }
            }
        }

        private void DrawFreecamClickMode()
        {
            GUILayout.Label("Use freecam to position the camera, then left-click in the world to add points.");
            GUILayout.Space(4f);

            if (_freecamActive)
            {
                if (GUILayout.Button("Stop Freecam (camstop)", GUILayout.Width(150f)))
                {
                    CheatMenuAccess.FireCommand("camstop");
                    _freecamActive = false;
                }
                GUILayout.Label("Freecam is ACTIVE. Use your input to move the camera, then click 'Stop Freecam'.", GetWarningLabelStyle());
            }
            else
            {
                if (GUILayout.Button("Start Freecam (camstop)", GUILayout.Width(150f)))
                {
                    CheatMenuAccess.FireCommand("camstop");
                    _freecamActive = true;
                }
                GUILayout.Label("Click to activate freecam mode.");
            }

            GUILayout.Space(4f);
            GUILayout.Label("Left-click in the world while freecam is active to add a routine point.");
        }

        public void OnWizardUpdate()
        {
            if (!_freecamActive || _editorMode != RoutineEditorMode.FreecamClick)
                return;

            if (!EditorInput.GetMouseButtonDown(0))
                return;

            if (!TryGetMouseWorldPosition(out Vector2 worldPosition))
                return;

            TargetPoints().Add(worldPosition);
            _serializedPayload = JsonSerializer.Serialize(_cachedState, JsonOptions);
            _lastPayload = _serializedPayload;
            _changedFromUpdate = true;
        }

        internal static bool TryGetMouseWorldPosition(out Vector2 worldPosition)
        {
            worldPosition = default;

            Camera? camera = Camera.main;
            if (camera == null)
                return false;

            Ray ray = camera.ScreenPointToRay(EditorInput.MousePosition);
            Plane worldPlane = new(Vector3.forward, Vector3.zero);
            if (!worldPlane.Raycast(ray, out float enter))
                return false;

            Vector3 hitPoint = ray.GetPoint(enter);
            worldPosition = new Vector2(hitPoint.x, hitPoint.y);
            return true;
        }

        private void CleanupFreecam()
        {
            if (_freecamActive)
            {
                CheatMenuAccess.FireCommand("camstop");
                _freecamActive = false;
            }
        }

        private static void FindOrCreateVisualizer()
        {
            if (_visualizer != null)
                return;

            GameObject visualizerObject = GameObject.Find("RoutinePointVisualizer");
            if (visualizerObject == null)
            {
                visualizerObject = new GameObject("RoutinePointVisualizer");
                UnityEngine.Object.DontDestroyOnLoad(visualizerObject);
            }

            _visualizer = visualizerObject.GetComponent<RoutinePointVisualizer>();
            if (_visualizer == null)
            {
                _visualizer = visualizerObject.AddComponent<RoutinePointVisualizer>();
            }
        }

        public void ApplyToCreator(NpcCreator creator, string? payload)
        {
            RoutineEditorState state = Parse(payload);
            state.Places.RemoveAll(place => place.Points.Count == 0);
            if (state.Points.Count == 0 && state.Places.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(state.GraphId))
                    MelonLogger.Warning($"[Routines] routine graph '{state.GraphId}' of an NPC placement is ignored because its routine has no points. Add at least one point.");
                return;
            }

            RoutineModule module = new RoutineModule().WithGraph(state.GraphId);
            if (state.Points.Count > 0) module.WithPlace(new RoutinePlaceOverride { Points = state.Points, Times = state.Times.Count == 0 ? null : state.Times });

            foreach (RoutinePlaceOverride place in state.Places)
            {
                place.Conditions?.RemoveAll(condition => string.IsNullOrWhiteSpace(condition.GVarList) || string.IsNullOrWhiteSpace(condition.Var));
                if (place.Times is { Count: 0 }) place.Times = null;
                module.WithPlace(place);
            }

            creator.WithModule(module);
        }

        private static RoutineEditorState Parse(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload))
                return new RoutineEditorState();

            try
            {
                RoutineEditorState state = JsonSerializer.Deserialize<RoutineEditorState>(payload, JsonOptions) ?? new RoutineEditorState();
                state.Points ??= [];
                state.Places ??= [];
                state.Times ??= [];
                foreach (RoutinePlaceOverride place in state.Places)
                {
                    place.Points ??= [];
                }

                return state;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[Routines] the routine of an NPC placement could not be read and is ignored: " + e.Message);
                return new RoutineEditorState();
            }
        }

        private void SyncUiState(string? payload)
        {
            if (_changedFromUpdate)
            {
                _changedFromUpdate = false;
                return;
            }
            string normalizedPayload = payload ?? string.Empty;
            if (string.Equals(_lastPayload, normalizedPayload, StringComparison.Ordinal))
                return;

            _cachedState = Parse(payload);
            _graphHint = null;
            _serializedPayload = JsonSerializer.Serialize(_cachedState, JsonOptions);
            _lastPayload = normalizedPayload;
        }

        private enum RoutineEditorMode
        {
            Manual,
            FreecamClick
        }

        private static GUIStyle GetHintLabelStyle()
        {
            _hintLabelStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 10
            };
            _hintLabelStyle.normal.textColor = Color.gray;
            return _hintLabelStyle;
        }

        private static GUIStyle GetWarningLabelStyle()
        {
            _warningLabelStyle ??= new GUIStyle(GUI.skin.label);
            _warningLabelStyle.normal.textColor = Color.yellow;
            return _warningLabelStyle;
        }

        private static GUIStyle GetErrorLabelStyle()
        {
            _errorLabelStyle ??= new GUIStyle(GUI.skin.label);
            _errorLabelStyle.normal.textColor = Color.red;
            return _errorLabelStyle;
        }

        private sealed class RoutineEditorState
        {
            public List<Vector2> Points { get; set; } = [];

            public string? GraphId { get; set; }

            public List<string> Times { get; set; } = [];

            public List<RoutinePlaceOverride> Places { get; set; } = [];
        }
    }
}






