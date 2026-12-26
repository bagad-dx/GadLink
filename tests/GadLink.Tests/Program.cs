using GadLink.Core;

var passed = 0;
var failed = 0;

void Check(string name, bool condition)
{
    if (condition) { passed++; Console.WriteLine($"  ok   {name}"); }
    else { failed++; Console.WriteLine($"  FAIL {name}"); }
}

Console.WriteLine("== Packet codec ==");
{
    var key = GadCrypto.RandomBytes(32);
    var packet = new Packet(PacketType.Key, 42, Payloads.Key(0x41, 0x1E, true, false));
    var wire = PacketCodec.Encode(packet, key);
    Check("roundtrip with key",
        PacketCodec.TryDecode(wire, key, out var decoded)
        && decoded.Type == PacketType.Key && decoded.Seq == 42
        && Payloads.TryParseKey(decoded.Payload, out var vk, out var scan, out var down, out var ext)
        && vk == 0x41 && scan == 0x1E && down && !ext);

    var tampered = wire.ToArray();
    tampered[12] ^= 0xFF;
    Check("tampered payload rejected", !PacketCodec.TryDecode(tampered, key, out _));
    Check("wrong key rejected", !PacketCodec.TryDecode(wire, GadCrypto.RandomBytes(32), out _));
    Check("truncated rejected", !PacketCodec.TryDecode(wire[..8], key, out _));

    var plain = PacketCodec.Encode(new Packet(PacketType.Discover, 1,
        Payloads.Identity(Guid.NewGuid(), "PC-BAGAS", GadCrypto.RandomBytes(16))), null);
    Check("discovery without key roundtrip",
        PacketCodec.TryDecode(plain, null, out var d)
        && Payloads.TryParseIdentity(d.Payload, out _, out var name, out var nonce, out _)
        && name == "PC-BAGAS" && nonce.Length == 16);
}

Console.WriteLine("== Payloads ==");
{
    Check("mouse move abs normalization",
        Payloads.TryParseMouseMoveAbs(Payloads.MouseMoveAbs(960, 540, 1920, 1080), out var xn, out var yn)
        && xn is > 32000 and < 33500 && yn is > 32000 and < 33500);
    Check("mouse button x2",
        Payloads.TryParseMouseButton(Payloads.MouseButton(4, true), out var btn, out var bdown)
        && btn == 4 && bdown);
    Check("wheel negative horizontal",
        Payloads.TryParseMouseWheel(Payloads.MouseWheel(-120, true), out var delta, out var horiz)
        && delta == -120 && horiz);
    var text = "Halo, ini clipboard GadLink — éè 🚀";
    Check("clipboard unicode roundtrip",
        Payloads.ParseClipboardText(Payloads.ClipboardText(text)) == text);
    Check("screen info roundtrip",
        Payloads.TryParseScreenInfo(Payloads.ScreenInfo(1920, 1080), out var w, out var h)
        && w == 1920 && h == 1080);
}

Console.WriteLine("== Pairing crypto ==");
{
    var deviceId = Guid.NewGuid();
    var nonce = GadCrypto.RandomBytes(16);
    var code = GadCrypto.GeneratePairingCode();
    Check("code is 6 digits", code.Length == 6 && code.All(char.IsDigit));

    var proof = GadCrypto.PairingProof(code, deviceId, nonce);
    Check("correct code proof verifies", GadCrypto.VerifyPairingProof(code, deviceId, nonce, proof));
    Check("wrong code proof rejected", !GadCrypto.VerifyPairingProof("000000" == code ? "111111" : "000000", deviceId, nonce, proof));

    // Full first-pairing exchange: server secret encrypted under code-derived key.
    var clientNonce = GadCrypto.RandomBytes(16);
    var serverNonce = GadCrypto.RandomBytes(16);
    var secret = GadCrypto.RandomBytes(GadCrypto.SecretSize);
    var transportKey = GadCrypto.PairingTransportKey(code, clientNonce, serverNonce);
    var blob = GadCrypto.Encrypt(transportKey, secret);
    Check("secret decrypts with code key",
        GadCrypto.TryDecrypt(transportKey, blob, out var recovered)
        && recovered.SequenceEqual(secret));
    Check("secret not decryptable with wrong code",
        !GadCrypto.TryDecrypt(
            GadCrypto.PairingTransportKey("999999" == code ? "888888" : "999999", clientNonce, serverNonce),
            blob, out _));

    // Trusted reconnect + session.
    var helloNonce = GadCrypto.RandomBytes(16);
    var helloProof = GadCrypto.SecretProof(secret, deviceId, helloNonce);
    Check("trusted proof verifies", GadCrypto.VerifySecretProof(secret, deviceId, helloNonce, helloProof));
    Check("trusted proof rejects other secret",
        !GadCrypto.VerifySecretProof(GadCrypto.RandomBytes(32), deviceId, helloNonce, helloProof));

    var sessionKey = GadCrypto.SessionKey(secret, clientNonce, serverNonce);
    var sessionKey2 = GadCrypto.SessionKey(secret, clientNonce, GadCrypto.RandomBytes(16));
    Check("session key fresh per nonce", !sessionKey.SequenceEqual(sessionKey2));

    var encrypted = GadCrypto.Encrypt(sessionKey, Payloads.ClipboardText("rahasia"));
    Check("session payload encrypt/decrypt",
        GadCrypto.TryDecrypt(sessionKey, encrypted, out var plain)
        && Payloads.ParseClipboardText(plain) == "rahasia");
}

Console.WriteLine("== Edge switch: remote on the right ==");
{
    var edge = new EdgeSwitch(1920, 1080, 1366, 768) { Position = EdgePosition.Right, DwellMs = 150 };
    Check("middle of screen does nothing", edge.OnLocalMove(960, 540, 0) == SwitchAction.None);
    Check("touching edge starts dwell only", edge.OnLocalMove(1919, 540, 100) == SwitchAction.None);
    Check("still dwelling", edge.OnLocalMove(1919, 545, 200) == SwitchAction.None);
    Check("dwell elapsed -> enter remote", edge.OnLocalMove(1919, 545, 260) == SwitchAction.EnterRemote);
    Check("virtual cursor at remote left edge, scaled y",
        edge.IsRemote && edge.VirtualX == 0 && Math.Abs(edge.VirtualY - 386) < 3);

    Check("move inside remote", edge.OnRemoteDelta(500, 100, out _, out _) == SwitchAction.None
        && edge.VirtualX == 500);
    Check("clamp at remote right edge",
        edge.OnRemoteDelta(5000, 0, out _, out _) == SwitchAction.None && edge.VirtualX == 1365);
    Check("clamp at remote bottom edge",
        edge.OnRemoteDelta(0, 5000, out _, out _) == SwitchAction.None && edge.VirtualY == 767);

    edge.OnRemoteDelta(-1365, -300, out _, out _); // back to x=0, y~467
    // Small pushes must accumulate past the exit threshold.
    Check("small push back does not exit yet",
        edge.OnRemoteDelta(-1, 0, out _, out _) == SwitchAction.None && edge.IsRemote);
    var action = edge.OnRemoteDelta(-10, 0, out var exitX, out var exitY);
    Check("push back across entry edge -> exit", action == SwitchAction.ExitRemote && !edge.IsRemote);
    Check("exit lands inside local right edge", exitX == 1915 && exitY is > 600 and < 720);
}

Console.WriteLine("== Edge switch: corner dead zone + other positions ==");
{
    var edge = new EdgeSwitch(1920, 1080, 1366, 768) { Position = EdgePosition.Right, DwellMs = 0 };
    Check("top-right corner does not enter", edge.OnLocalMove(1919, 10, 0) == SwitchAction.None);
    Check("bottom-right corner does not enter", edge.OnLocalMove(1919, 1070, 0) == SwitchAction.None);
    Check("leaving edge resets dwell",
        edge.OnLocalMove(1919, 540, 1000) == SwitchAction.EnterRemote); // dwell 0 here

    var left = new EdgeSwitch(1920, 1080, 1366, 768) { Position = EdgePosition.Left, DwellMs = 100 };
    Check("left edge dwell", left.OnLocalMove(0, 540, 0) == SwitchAction.None);
    Check("left edge enter", left.OnLocalMove(0, 540, 150) == SwitchAction.EnterRemote
        && left.VirtualX == 1365);
    Check("left small push accumulates",
        left.OnRemoteDelta(1, 0, out _, out _) == SwitchAction.None && left.IsRemote);
    Check("left exit back", left.OnRemoteDelta(5, 0, out var lx, out _) == SwitchAction.ExitRemote && lx == 4);

    var bottom = new EdgeSwitch(1920, 1080, 1366, 768) { Position = EdgePosition.Bottom, DwellMs = 0 };
    Check("bottom enter", bottom.OnLocalMove(960, 1079, 0) == SwitchAction.EnterRemote
        && bottom.VirtualY == 0);
    var (fx, fy) = bottom.ForceExit();
    Check("force exit returns inside bottom edge", fy == 1075 && fx is > 900 and < 1020 && !bottom.IsRemote);
}

Console.WriteLine();
Console.WriteLine($"Hasil: {passed} lolos, {failed} gagal");
return failed == 0 ? 0 : 1;
