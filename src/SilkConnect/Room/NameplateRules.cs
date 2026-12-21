namespace SilkConnect.Room;

// Adapted from HollowConnect OverheadNameFont (cea887fdc88f9a132ce1bad31a38a73061316de2).
// SPDX-License-Identifier: GPL-3.0-only
internal static class NameplateRules
{
    internal static int ReadScalar(string name, ref int index)
    {
        if (char.IsSurrogatePair(name, index)) return char.ConvertToUtf32(name, index++);
        return char.IsSurrogate(name[index]) ? -1 : name[index];
    }

    internal static bool NeedsCjkPreset(string name)
    {
        for (int i = 0; i < name.Length; i++)
        {
            int c = ReadScalar(name, ref i);
            if (c is 0x3005 or 0x3007 or >= 0x3040 and <= 0x30ff or >= 0x31f0 and <= 0x31ff or
                >= 0x3400 and <= 0x4dbf or >= 0x4e00 and <= 0x9fff or >= 0xf900 and <= 0xfaff or
                >= 0xff66 and <= 0xff9f or >= 0x1aff0 and <= 0x1b16f or >= 0x20000 and <= 0x2ee5f or
                >= 0x2f800 and <= 0x2fa1f or >= 0x30000 and <= 0x323af) return true;
        }
        return false;
    }
}
