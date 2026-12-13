#if WITH_SSMP
using System;
using System.Reflection;
using SSMP.Networking.Packet;

namespace SilkConnect.Room;

// The verified SSMP 0.3.1 SendPacket only calls Packet.ToArray before forwarding
// to its transport. Split owns each fragment outright, so it can be wrapped in
// SSMP's read-only packet without the writable list and its second byte copy.
internal static class SsmpFragmentPackets
{
    internal static readonly Type PacketType = typeof(IPacket).Assembly.GetType("SSMP.Networking.Packet.Packet", true)!;
    private static readonly ConstructorInfo ReadOnlyPacket = PacketType.GetConstructor(
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
        new[] { typeof(byte[]), typeof(int), typeof(int) }, null)
        ?? throw new MissingMethodException(PacketType.FullName, ".ctor(byte[], int, int)");

    internal static void Send(object manager, MethodInfo sendPacket, byte[][] fragments, bool reliable)
    {
        // Argument arrays are local to this send. The transport still receives
        // an independent byte array, even if it retains it past this call.
        object[] constructorArgs = { null!, 0, 0 };
        object[] sendArgs = { null!, reliable };
        foreach (var part in fragments)
        {
            constructorArgs[0] = part;
            constructorArgs[2] = part.Length;
            sendArgs[0] = ReadOnlyPacket.Invoke(constructorArgs);
            sendPacket.Invoke(manager, sendArgs);
        }
    }
}
#endif
