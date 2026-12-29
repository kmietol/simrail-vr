using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Il2CppInterop.Common.XrefScans;
using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 3)
    throw new ArgumentException("Expected the original interop DLL, GameAssembly DLL, and output path.");

const string expectedInteropHash = "65AB051A681C2C1E52DF7596FF738BE401AAE72CFF882FF18241CF54A3EA38A4";
const string expectedGameHash = "B9F477B6D3395CDAAD6E0B1573A1434D599DB65652C85E6967DBFE62C066F870";

static void VerifyHash(string path, string expected)
{
    using var stream = File.OpenRead(path);
    using var sha256 = SHA256.Create();
    if (Convert.ToHexString(sha256.ComputeHash(stream)) != expected)
        throw new InvalidOperationException($"Unexpected file contents: {path}");
}

VerifyHash(args[0], expectedInteropHash);
VerifyHash(args[1], expectedGameHash);
if (File.Exists(args[2]))
    throw new IOException("The patch output already exists.");

// These RVAs are valid only for the GameAssembly.dll identified by the hash above.
const int fieldStaticGetValueRva = 0x5C24B0;
const int expectedDefaultFieldValueRva = 0x5ADCB0;
using (var game = File.OpenRead(args[1]))
using (var pe = new PEReader(game))
{
    var imageSize = pe.PEHeaders.PEHeader?.SizeOfImage
        ?? throw new InvalidOperationException("The game DLL has no PE header.");
    var image = Marshal.AllocHGlobal(imageSize);
    try
    {
        var gameBytes = File.ReadAllBytes(args[1]);
        foreach (var section in pe.PEHeaders.SectionHeaders)
        {
            if (section.SizeOfRawData > 0)
                Marshal.Copy(gameBytes, section.PointerToRawData, image + section.VirtualAddress, section.SizeOfRawData);
        }

        var exportTarget = XrefScannerLowLevel.JumpTargets(image + fieldStaticGetValueRva).Single();
        var staticTargets = XrefScannerLowLevel.JumpTargets(exportTarget).ToArray();
        if (staticTargets.Length == 0 || staticTargets.Length > 4)
            throw new InvalidOperationException("Unexpected static field traversal.");
        var internalTargets = XrefScannerLowLevel.JumpTargets(staticTargets[^1]).ToArray();
        var target = internalTargets.Length == 3 ? internalTargets[^1] : internalTargets.First();
        if (target != image + expectedDefaultFieldValueRva)
            throw new InvalidOperationException("The xref traversal did not find the verified field-value function.");
        Console.WriteLine("Verified the installed interop xref scanner resolves the expected game function.");
    }
    finally
    {
        Marshal.FreeHGlobal(image);
    }
}

using var assembly = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters { InMemory = true });
if (assembly.Name.HasPublicKey)
    throw new InvalidOperationException("The interop assembly is strong-named; refusing to modify it.");

var hook = assembly.MainModule.GetType(
    "Il2CppInterop.Runtime.Injection.Hooks.Class_GetFieldDefaultValue_Hook")
    ?? throw new InvalidOperationException("The interop hook was not found.");
var findTarget = hook.Methods.Single(m => m.Name == "FindTargetMethod" && !m.IsStatic);
var findByXref = hook.Methods.Single(m => m.Name == "FindClassGetFieldDefaultValueXref" && m.IsStatic);
if (findTarget.ReturnType.FullName != "System.IntPtr" ||
    findTarget.Parameters.Count != 0 ||
    findByXref.ReturnType.FullName != "System.IntPtr" ||
    findByXref.Parameters.Count != 1 ||
    findByXref.Parameters[0].ParameterType.FullName != "System.Boolean")
    throw new InvalidOperationException("Unexpected interop hook method signatures.");

findTarget.Body.ExceptionHandlers.Clear();
findTarget.Body.Variables.Clear();
findTarget.Body.Instructions.Clear();
var il = findTarget.Body.GetILProcessor();
il.Append(il.Create(OpCodes.Ldc_I4_0));
il.Append(il.Create(OpCodes.Call, findByXref));
il.Append(il.Create(OpCodes.Ret));
assembly.Write(args[2]);

using var result = AssemblyDefinition.ReadAssembly(args[2]);
var patched = result.MainModule.GetType(hook.FullName).Methods.Single(m => m.Name == "FindTargetMethod");
if (patched.Body.Instructions.Count != 3 ||
    patched.Body.Instructions[0].OpCode != OpCodes.Ldc_I4_0 ||
    patched.Body.Instructions[1].OpCode != OpCodes.Call ||
    ((MethodReference)patched.Body.Instructions[1].Operand).FullName != findByXref.FullName ||
    patched.Body.Instructions[2].OpCode != OpCodes.Ret)
    throw new InvalidOperationException("Patched method verification failed.");

if (result.Name.FullName != assembly.Name.FullName)
    throw new InvalidOperationException("The assembly identity changed.");
var originalMethods = assembly.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
    .ToDictionary(m => m.FullName);
var resultMethods = result.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
    .ToDictionary(m => m.FullName);
if (originalMethods.Count != resultMethods.Count)
    throw new InvalidOperationException("The number of methods changed.");
foreach (var entry in originalMethods)
{
    if (!resultMethods.TryGetValue(entry.Key, out var actual) ||
        !entry.Value.Body.Instructions.Select(i => i.ToString())
            .SequenceEqual(actual.Body.Instructions.Select(i => i.ToString())))
        throw new InvalidOperationException($"Unexpected method change: {entry.Key}");
}

Console.WriteLine("Created and verified a patched interop DLL using the built-in xref traversal.");
