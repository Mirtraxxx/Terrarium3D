using Terraria.ModLoader;

namespace Terrarium3D
{
    public class Terrarium3D : Mod
    {
        public static ModKeybind Toggle3DKey { get; private set; }

        public override void Load()
        {
            Toggle3DKey = KeybindLoader.RegisterKeybind(this, "Toggle3DMode", "V");
        }

        public override void Unload()
        {
            Toggle3DKey = null;
        }
    }
}
