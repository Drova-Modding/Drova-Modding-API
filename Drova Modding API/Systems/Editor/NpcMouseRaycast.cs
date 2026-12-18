#if DEBUG
using Il2CppDrova;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;

namespace Drova_Modding_API.Systems.Editor
{
    /// <summary>
    /// A class that casts a ray from the mouse position and detects if it _hits an NPC.
    /// </summary>
    /// <param name="ptr">Do not instantiate with new</param>
    [RegisterTypeInIl2Cpp]
    public class NpcMouseRaycast(IntPtr ptr) : MonoBehaviour(ptr)
    {
        private readonly Il2CppStructArray<RaycastHit2D> _hits = new RaycastHit2D[10];
        private readonly string[] _ignoredLayers = ["VisibleTrigger", "HitReceiver_CombatMusic", "HitReceiver_GroupEntities"];
        private Camera? _camera;
        
        internal void Awake()
        {
            _camera = Camera.main;
        }

        internal void Update()
        {
            if (EditorInput.GetMouseButtonDown(0))
            {
                CastRayFromMouse();
            }
        }

        [HideFromIl2Cpp]
        void CastRayFromMouse()
        {
            if (!_camera) _camera = Camera.main;
            if (!_camera) return;
            Vector3 mousePosition = _camera.ScreenToWorldPoint(EditorInput.MousePosition);
            Vector2 mousePosition2D = new(mousePosition.x, mousePosition.y);

            int hitCount = Physics2D.RaycastNonAlloc(mousePosition2D, Vector2.down, _hits, 10f);

            if (hitCount > 0)
            {
                for (int i = 0; i < hitCount; i++)
                {
                    RaycastHit2D hit = _hits[i];
                    Collider2D collider = hit.collider;
                    if (!collider) continue;
                    if (_ignoredLayers.Any((ignore) => collider.name == ignore)) continue;
                    Actor npc = collider.GetComponent<Actor>();
                    // Npc Shadow
                    if (npc)
                    {
                        EditorManager.TriggerNpcSelected(npc);
                        return;
                    }
                    Transform parent = collider.transform.parent;
                    if (!parent) continue;
                    npc = parent.GetComponent<Actor>();
                    // NPC trigger colliders
                    if (npc)
                    {
                        EditorManager.TriggerNpcSelected(npc);
                        return;
                    }
                }
            }
        }
    }
}
#endif
