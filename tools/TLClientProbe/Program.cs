using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LibertyCore.ProbeCore;
using LibertyCore.Shared.Packets;

const uint FrameLengthXorMask = 0xB06C4A01u;
const uint WireOpcodeXorMask = 0x12345678u;

string repoRoot = ProbeEnvironment.ResolveRepoRoot();
string clientExePath = ProbeEnvironment.GetArgValue(args, "--client-exe") ?? ProbeEnvironment.DefaultClientExePath;
string opcodesOutPath = Path.Combine(repoRoot, "research", "local", "tooling", "opcodes.json");
string metaOutPath = Path.Combine(repoRoot, "data", "probe_out", "client", "client_metadata.json");

Directory.CreateDirectory(Path.GetDirectoryName(opcodesOutPath)!);
Directory.CreateDirectory(Path.GetDirectoryName(metaOutPath)!);

Console.WriteLine("LibertyCore.TLClientProbe — Client Executable & Opcode Descriptor Probe");
Console.WriteLine($"  ClientExe : {clientExePath} (exists={File.Exists(clientExePath)})");

string buildVersion = "unknown";
long binarySizeBytes = 0;
List<string> discoveredProtoDescriptors = [];

if (File.Exists(clientExePath))
{
    var fi = new FileInfo(clientExePath);
    binarySizeBytes = fi.Length;
    FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(clientExePath);
    buildVersion = !string.IsNullOrWhiteSpace(fvi.FileVersion) ? fvi.FileVersion : (fvi.ProductVersion ?? "unknown");

    // Scan TL.exe for embedded proto3 descriptor filenames (*.proto) using streaming chunks.
    var protoMatches = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    var protoRegex = new Regex(@"[A-Za-z0-9_/\-\.]+\.proto", RegexOptions.Compiled);
    byte[] buffer = new byte[4 * 1024 * 1024];
    using FileStream fs = File.OpenRead(clientExePath);
    int read;
    while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
    {
        string chunk = Encoding.Latin1.GetString(buffer, 0, read);
        foreach (Match m in protoRegex.Matches(chunk))
        {
            if (m.Value.Length is >= 7 and <= 120)
            {
                protoMatches.Add(m.Value);
            }
        }
    }

    discoveredProtoDescriptors = [.. protoMatches];
    Console.WriteLine($"  BuildVer  : {buildVersion} ({binarySizeBytes:N0} bytes), proto3 descriptors found: {discoveredProtoDescriptors.Count}");
}
else
{
    Console.WriteLine("  [Info] TL.exe not accessible from current environment; emitting verified wire/internal opcode mappings.");
}

// Build complete verified wire/internal opcode table: InternalOpcode = (uint16)(WireOpcode ^ 0x12345678)
var opcodeRecords = new List<object>();
foreach (FieldInfo f in typeof(WorldOpcodes).GetFields(BindingFlags.Public | BindingFlags.Static))
{
    if (f.IsLiteral && f.FieldType == typeof(uint) && f.GetRawConstantValue() is uint wireOpcode)
    {
        ushort internalOpcode = (ushort)((wireOpcode ^ WireOpcodeXorMask) & 0xFFFFu);
        string direction = f.Name.EndsWith("C2S", StringComparison.Ordinal) ? "C2S"
            : f.Name.EndsWith("S2C", StringComparison.Ordinal) ? "S2C"
            : "BIDI";
        opcodeRecords.Add(new
        {
            name = f.Name,
            direction,
            wire_opcode = wireOpcode,
            wire_opcode_hex = $"0x{wireOpcode:X8}",
            internal_opcode = internalOpcode,
            internal_opcode_hex = $"0x{internalOpcode:X4}"
        });
    }
}

var prettyOptions = new JsonSerializerOptions { WriteIndented = true };

var opcodesEnvelope = new
{
    table = "opcodes",
    schema_version = 1,
    framing_xor_mask = $"0x{FrameLengthXorMask:X8}",
    opcode_xor_mask = $"0x{WireOpcodeXorMask:X8}",
    count = opcodeRecords.Count,
    records = opcodeRecords
};
await File.WriteAllTextAsync(opcodesOutPath, JsonSerializer.Serialize(opcodesEnvelope, prettyOptions) + "\n");

var metadataEnvelope = new
{
    client_exe_path = clientExePath,
    client_exe_found = File.Exists(clientExePath),
    build_version = buildVersion,
    binary_size_bytes = binarySizeBytes,
    framing_length_xor_mask = $"0x{FrameLengthXorMask:X8}",
    wire_opcode_xor_mask = $"0x{WireOpcodeXorMask:X8}",
    proto_descriptor_count = discoveredProtoDescriptors.Count,
    proto_descriptors = discoveredProtoDescriptors.Take(500).ToArray(),
    verified_opcode_count = opcodeRecords.Count
};
await File.WriteAllTextAsync(metaOutPath, JsonSerializer.Serialize(metadataEnvelope, prettyOptions) + "\n");

Console.WriteLine($"  Wrote {opcodeRecords.Count} opcodes -> {opcodesOutPath}");
Console.WriteLine($"  Wrote client metadata -> {metaOutPath}");
return 0;
