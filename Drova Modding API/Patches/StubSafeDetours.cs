using MelonLoader;
using MonoMod.RuntimeDetour;

namespace Drova_Modding_API.Patches
{
    /// <summary>
    /// Keeps the hooks of all mods from crashing the game at startup. .NET enters many methods through an 8 byte stub that also
    /// tells which method it belongs to. While .NET optimises in the background, MonoMod sometimes takes the stub for the method
    /// and overwrites 6 bytes of it. The next class that derives from the hooked one then crashes the runtime.
    /// </summary>
    internal sealed class StubSafeDetours : IDetourNativePlatform
    {
        /// <summary>MonoMod's 5 byte jump. It has the form .NET itself writes into a stub.</summary>
        private const byte Rel32 = 0;

        private readonly IDetourNativePlatform _inner;

        private StubSafeDetours(IDetourNativePlatform inner)
        {
            _inner = inner;
        }

        /// <summary>Must run before the first hook of any mod.</summary>
        internal static void Install()
        {
            try
            {
                DetourHelper.Native = new StubSafeDetours(DetourHelper.Native);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[StubSafeDetours] not installed, the game may crash at startup now and then: " + e.Message);
            }
        }

        public NativeDetourData Create(IntPtr from, IntPtr to, byte? type = null)
        {
            return _inner.Create(from, to, type ?? (IsStub(from) && IsNear(from, to) ? Rel32 : null));
        }

        private static unsafe bool IsStub(IntPtr code)
        {
            byte* bytes = (byte*)code;
            return bytes[0] is (0xE8 or 0xE9) && bytes[5] is (0x5E or 0x5F);
        }

        private static bool IsNear(IntPtr from, IntPtr to)
        {
            long distance = (long)to - ((long)from + 5);
            return distance == (int)distance;
        }

        public void Free(NativeDetourData detour) => _inner.Free(detour);

        public void Apply(NativeDetourData detour) => _inner.Apply(detour);

        public void Copy(IntPtr src, IntPtr dst, byte type) => _inner.Copy(src, dst, type);

        public void MakeWritable(IntPtr src, uint size) => _inner.MakeWritable(src, size);

        public void MakeExecutable(IntPtr src, uint size) => _inner.MakeExecutable(src, size);

        public void MakeReadWriteExecutable(IntPtr src, uint size) => _inner.MakeReadWriteExecutable(src, size);

        public void FlushICache(IntPtr src, uint size) => _inner.FlushICache(src, size);

        public IntPtr MemAlloc(uint size) => _inner.MemAlloc(size);

        public void MemFree(IntPtr ptr) => _inner.MemFree(ptr);
    }
}
