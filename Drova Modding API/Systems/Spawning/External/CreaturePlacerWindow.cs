using System.Reflection;
using Drova_Modding_API.Access;
using Drova_Modding_API.Systems.Editor;
using Drova_Modding_API.Systems.ModdingUI;
using UnityEngine;
using UnityEngine.AddressableAssets;

namespace Drova_Modding_API.Systems.Spawning
{
    /// <summary>
    /// The in-game creature placer: pick a creature, click in the world, and it stands there for good, saved to
    /// <c>CreaturePlacement/&lt;mod&gt;.json</c> at once. Opened from the Modding Tools window.
    /// </summary>
    internal static class CreaturePlacerWindow
    {
        private const string InputOwner = "CreaturePlacer";
        private const float Width = 380f;
        private const float Top = 64f;
        private const float Margin = 16f;
        private const float Row = 24f;
        private const int PlacedRows = 5;

        private static bool _open;
        private static string _search = string.Empty;
        private static string _modFile = string.Empty;
        private static string? _picked;
        private static int _firstRow;
        private static List<string>? _creatures;
        private static List<string>? _matches;

        internal static void Toggle() => SetOpen(!_open);

        /// <summary>
        /// Draws the window and handles clicks in the world. Called from the API melon's <c>OnGUI</c>.
        /// </summary>
        internal static void Draw()
        {
            if (!_open)
            {
                return;
            }

            Rect panel = new(Margin, Top, Width, Screen.height - Top - Margin);
            GUI.Box(panel, GUIContent.none, FlatGuiStyles.Panel);
            float x = panel.x + 10f;
            float y = panel.y + 8f;
            float width = Width - 20f;

            GUI.Label(new Rect(x, y, width, Row), "Creature Placer", FlatGuiStyles.Title);
            if (GUI.Button(new Rect(panel.xMax - 90f, y, 80f, Row), "Close", FlatGuiStyles.Button))
            {
                SetOpen(false);
                return;
            }

            y += Row + 4f;
            string hint = _picked == null ? "Pick a creature below, then click in the world." : $"Click in the world to place {_picked}. Right click: cancel.";
            GUI.Label(new Rect(x, y, width, Row), hint, FlatGuiStyles.Hint);
            y += Row;

            GUI.Label(new Rect(x, y, 70f, Row), "Mod file", FlatGuiStyles.Label);
            _modFile = GUI.TextField(new Rect(x + 70f, y, width - 70f, Row), _modFile, FlatGuiStyles.Field);
            y += Row + 6f;

            y = DrawPlaced(x, y, width);
            DrawCreatureList(panel, x, y, width);
            HandleWorldInput(panel);
        }

        /// <summary>
        /// The creatures of the mod file, newest last, each with a button that takes it out of the world and the file.
        /// </summary>
        private static float DrawPlaced(float x, float y, float width)
        {
            string file = ModCreationContext.SanitizeFileStem(_modFile);
            List<ExternalCreatureDefinition> placed = ExternalCreaturePlacementSystem.Definitions.Values
                .Where(definition => ExternalCreaturePlacementSystem.GetSourceFileStem(definition.Id).Equals(file, StringComparison.OrdinalIgnoreCase))
                .ToList();

            GUI.Label(new Rect(x, y, width, Row), $"Placed in {file}.json ({placed.Count})", FlatGuiStyles.Label);
            y += Row;
            foreach (ExternalCreatureDefinition definition in placed.Skip(Math.Max(0, placed.Count - PlacedRows)))
            {
                GUI.Label(new Rect(x, y, width - 74f, Row), $"{definition.Creature}  ({definition.X:0}, {definition.Y:0})", FlatGuiStyles.Hint);
                if (GUI.Button(new Rect(x + width - 70f, y, 70f, Row), "Delete", FlatGuiStyles.Button))
                {
                    ExternalCreaturePlacementSystem.Remove(definition.Id);
                }

                y += Row + 2f;
            }

            return y + 6f;
        }

        private static void DrawCreatureList(Rect panel, float x, float y, float width)
        {
            string search = GUI.TextField(new Rect(x, y, width, Row), _search, FlatGuiStyles.Field);
            if (search != _search)
            {
                _search = search;
                _firstRow = 0;
                _matches = null;
            }

            y += Row + 4f;
            List<string> matches = _matches ??= GetCreatures()
                .Where(name => _search.Length == 0 || name.Contains(_search, StringComparison.OrdinalIgnoreCase))
                .ToList();

            Rect list = new(x, y, width, panel.yMax - y - 8f);
            int visible = Mathf.Max(1, (int)(list.height / (Row + 2f)));
            Event current = Event.current;
            if (current.type == EventType.ScrollWheel && list.Contains(current.mousePosition))
            {
                _firstRow += current.delta.y > 0 ? 3 : -3;
                current.Use();
            }

            _firstRow = Mathf.Clamp(_firstRow, 0, Mathf.Max(0, matches.Count - visible));
            for (int i = _firstRow; i < matches.Count && i < _firstRow + visible; i++)
            {
                GUIStyle style = matches[i] == _picked ? FlatGuiStyles.SelectedButton : FlatGuiStyles.Button;
                if (GUI.Button(new Rect(x, list.y + (i - _firstRow) * (Row + 2f), width, Row), matches[i], style))
                {
                    _picked = matches[i] == _picked ? null : matches[i];
                }
            }
        }

        private static void HandleWorldInput(Rect panel)
        {
            Event current = Event.current;
            if (_picked == null || current.type != EventType.MouseDown || panel.Contains(current.mousePosition))
            {
                return;
            }

            if (current.button == 1)
            {
                _picked = null;
                current.Use();
                return;
            }

            Camera? camera = Camera.main;
            if (current.button != 0 || camera == null)
            {
                return;
            }

            Vector3 point = camera.ScreenToWorldPoint(new Vector3(current.mousePosition.x, Screen.height - current.mousePosition.y, -camera.transform.position.z));
            string file = ModCreationContext.SanitizeFileStem(_modFile);
            if (file.Length == 0)
            {
                ToastAccess.Show("Enter a mod file name first.");
                return;
            }

            int number = 1;
            while (ExternalCreaturePlacementSystem.Definitions.ContainsKey($"{file}_{_picked}_{number}"))
            {
                number++;
            }

            ExternalCreaturePlacementSystem.Place(new ExternalCreatureDefinition
            {
                Id = $"{file}_{_picked}_{number}",
                Creature = _picked,
                X = Mathf.Round(point.x),
                Y = Mathf.Round(point.y)
            }, file);
            current.Use();
        }

        /// <summary>
        /// Every creature and bandit the game ships, by the name a placement file uses.
        /// </summary>
        private static List<string> GetCreatures()
        {
            if (_creatures != null)
            {
                return _creatures;
            }

            _creatures = [];
            foreach (Type source in new[] { typeof(AddressableAccess.Creatures), typeof(AddressableAccess.Bandits) })
            {
                _creatures.AddRange(source.GetFields(BindingFlags.Public | BindingFlags.Static)
                    .Where(field => typeof(AssetReference).IsAssignableFrom(field.FieldType))
                    .Select(field => field.Name));
            }

            _creatures.Sort(StringComparer.OrdinalIgnoreCase);
            return _creatures;
        }

        private static void SetOpen(bool open)
        {
            if (_open == open)
            {
                return;
            }

            _open = open;
            InputAccess.SetGameplayInputBlocked(InputOwner, open);
            _picked = null;
            if (open && _modFile.Length == 0)
            {
                _modFile = ModCreationContext.GetCurrentModFileStemOrDefault("my_mod");
            }
        }
    }
}
