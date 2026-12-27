// CraftZero ABI v1, adapted for .NET 10 from CraftZero e9d3174. See LICENSE.
using Microsoft.Win32.SafeHandles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CraftZero;

internal sealed partial class Inference : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "craftzero_inference";

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint cz_abi_version();

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint cz_create(string model, nint catalog, string cache, uint threads, out nint instance);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint cz_advise_json(Inference instance, string request, out nint result);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void cz_destroy(nint instance);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void cz_string_free(nint text);

    private static readonly Lock LoadLock = new();
    private static nint module;

    public Inference(string directory, string model, string cache) : base(true)
    {
        // Dalamud may load managed assemblies from memory. Use the plugin's actual
        // install directory and keep the native module alive for background workers.
        if (OperatingSystem.IsWindows())
        {
            lock (LoadLock)
            {
                if (module == 0)
                {
                    module = NativeLibrary.Load(Path.Combine(directory, Library + ".dll"));
                    NativeLibrary.SetDllImportResolver(typeof(Inference).Assembly,
                        static (name, _, _) => name == Library ? module : 0);
                }
            }
        }
        if (cz_abi_version() != 1)
            throw new InvalidOperationException("CraftZero 动态库 ABI 版本不兼容。");
        Check(cz_create(model, 0, cache, 1, out var instance));
        SetHandle(instance);
    }

    public string AdviseJson(string request)
    {
        Check(cz_advise_json(this, request, out var result));
        return Take(result);
    }

    protected override bool ReleaseHandle()
    {
        cz_destroy(handle);
        return true;
    }

    private static void Check(nint error)
    {
        if (error != 0) throw new InvalidOperationException(Take(error));
    }

    private static string Take(nint text)
    {
        try { return Marshal.PtrToStringUTF8(text) ?? throw new InvalidDataException("CraftZero 返回空指针。"); }
        finally { cz_string_free(text); }
    }
}
