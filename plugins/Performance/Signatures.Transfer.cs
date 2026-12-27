using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the transfer window (TransferWindow): the sending side of a multiplayer save transfer ----

    /// <summary>
    /// The sender's send loop (transfer): takes chunks off its pending list while fewer than 8 are in flight. Its
    /// vtable's slot 15.
    /// </summary>
    [Signature(Anchor = "Sending chunk ")] public const string TransferSend = "48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20 57 48 81 EC 30 01 00 00 48 8B D9 48 8B 01 FF 50 60";

    /// <summary>The sender's note of an acknowledged chunk (transfer, chunk index).</summary>
    [Signature(Anchor = "Chunk Received [")] public const string TransferChunkReceived = "48 89 5C 24 08 57 48 81 EC 40 01 00 00 0F 29 B4 24 30 01 00 00 48 63 FA 48 8B D9 3B 79 24 0F 8D";

    /// <summary>The sender's destructor (transfer, flags): its vtable's slot 0.</summary>
    [Signature] public const string TransferDtor = "48 89 5C 24 10 48 89 6C 24 18 56 48 83 EC 20 48 8D 05 E2 4D 86 00 8B F2 48 89 01 48 8B D9";

    /// <summary>The sender's start (transfer, chunks, flush the session): its vtable's slot 11. Counts the chunks.</summary>
    [Signature] public const string TransferStart = "48 89 54 24 10 53 55 56 57 41 54 41 55 41 56 41 57 48 81 EC 78 01 00 00 0F 29 B4 24 60 01 00 00 41 0F B6 D8";

    /// <summary>CSendChunk's constructor (command, chunk, index, transfer, target player) -> the command.</summary>
    [Signature(Anchor = "Sending blob size ")] public const string SendChunkCtor = "48 89 5C 24 20 48 89 4C 24 08 55 56 57 48 81 EC 30 01 00 00 49 8B F1 41 8B D8";

    /// <summary>The C++ operator new(size) -> memory.</summary>
    [Signature] public const string OperatorNew = "40 53 48 83 EC 20 48 8B D9 EB 0F 48 8B CB E8";

    /// <summary>The session's post (session, command, flush): queues the command for sending.</summary>
    [Signature] public const string SessionPostCommand = "48 89 5C 24 08 55 56 57 48 8D AC 24 70 FF FF FF 48 81 EC 90 01 00 00 48 8B FA 48 8B D9 33 F6";

    /// <summary>The Steam send (self, peer, data, length, channel) -> whether the packet went out.</summary>
    [Signature(Anchor = "Packet of ")] public const string SteamSendPacket = "48 89 5C 24 18 48 89 4C 24 08 55 56 57 41 54 41 55 41 56 41 57 48 81 EC 50 01 00 00 41 8B F1 4D 8B E0 4C 8B FA 40 32 FF 40 38 B9 D0 01 00 00 0F 84";
}
