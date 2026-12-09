using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Effects;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Shaders;

internal static class ShaderCompiler
{
    private const uint D3DCOMPILE_OPTIMIZATION_LEVEL3 = 1 << 15;

    [DllImport("D3DCompiler_47.dll", CallingConvention = CallingConvention.Winapi, CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(
        byte[] pSrcData,
        IntPtr srcDataSize,
        string? pSourceName,
        IntPtr pDefines,
        IntPtr pInclude,
        string pEntrypoint,
        string pTarget,
        uint flags1,
        uint flags2,
        out IntPtr ppCode,
        out IntPtr ppErrorMsgs);

    [ComImport, Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob
    {
        [PreserveSig] IntPtr GetBufferPointer();
        [PreserveSig] IntPtr GetBufferSize();
    }

    public static byte[]? CompileEmbeddedHlsl(string resourceName, string entryPoint, string target, out string? error)
    {
        error = null;
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            // The release embeds exactly the GPU bytecode exercised by WARP.
            // Source builds without the generated resources still compile HLSL.
            if (resourceName.EndsWith(".LiquidGlassGpu.hlsl", StringComparison.Ordinal))
            {
                using var compiled = asm.GetManifestResourceStream(
                    $"Flow.Launcher.Plugin.LiquidGlassPro.Shaders.Compiled.{entryPoint}.{target}.cso");
                if (compiled is not null && compiled.Length is >= 32 and <= 1048576)
                {
                    byte[] bytes = new byte[(int)compiled.Length];
                    compiled.ReadExactly(bytes);
                    if (bytes[0] == 'D' && bytes[1] == 'X' && bytes[2] == 'B' && bytes[3] == 'C')
                        return bytes;
                }
            }
            using var stream = asm.GetManifestResourceStream(resourceName);
            if (stream is null)
            {
                error = $"Embedded resource {resourceName} not found.";
                return null;
            }

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            byte[] srcBytes = ms.ToArray();

            int hr = D3DCompile(
                srcBytes,
                (IntPtr)srcBytes.Length,
                resourceName,
                IntPtr.Zero,
                IntPtr.Zero,
                entryPoint,
                target,
                D3DCOMPILE_OPTIMIZATION_LEVEL3,
                0,
                out IntPtr codePtr,
                out IntPtr errPtr);

            if (errPtr != IntPtr.Zero)
            {
                try
                {
                    var errBlob = (ID3DBlob)Marshal.GetObjectForIUnknown(errPtr);
                    int len = errBlob.GetBufferSize().ToInt32();
                    if (len > 0)
                    {
                        byte[] errBytes = new byte[len];
                        Marshal.Copy(errBlob.GetBufferPointer(), errBytes, 0, len);
                        error = Encoding.UTF8.GetString(errBytes).TrimEnd('\0');
                    }
                }
                finally
                {
                    Marshal.Release(errPtr);
                }
            }

            if (hr < 0 || codePtr == IntPtr.Zero)
            {
                error ??= $"D3DCompile({entryPoint}, {target}) failed with HRESULT 0x{hr:X8}";
                return null;
            }

            try
            {
                var blob = (ID3DBlob)Marshal.GetObjectForIUnknown(codePtr);
                int size = blob.GetBufferSize().ToInt32();
                byte[] bytecode = new byte[size];
                Marshal.Copy(blob.GetBufferPointer(), bytecode, 0, size);
                return bytecode;
            }
            finally
            {
                Marshal.Release(codePtr);
            }
        }
        catch (Exception ex)
        {
            error = ex.ToString();
            return null;
        }
    }

    public static PixelShader? CompileEmbeddedPixelShader(out string? error)
    {
        byte[]? bytecode = CompileEmbeddedHlsl(
            "Flow.Launcher.Plugin.LiquidGlassPro.Shaders.LiquidGlass.hlsl",
            "main",
            "ps_2_0",
            out error);

        if (bytecode is null) return null;

        var ps = new PixelShader();
        ps.SetStreamSource(new MemoryStream(bytecode));
        if (ps.CanFreeze) ps.Freeze();
        return ps;
    }
}
