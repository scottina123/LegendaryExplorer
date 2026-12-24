using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.Wwise.Effects;
using ME3Tweaks.Wwiser.Model.Plugins;

namespace LegendaryExplorerCore.Sound.GameAudio;

/// <summary>
/// Executes a native Wwise 2019.1 in-place effect plugin directly inside a converted
/// <c>MassEffect2.exe</c> or <c>MassEffect3.exe</c> DLL using unmanaged C++ vtable interop.
/// </summary>
public sealed unsafe class NativeWwisePluginEffect : IWwiseEffect, IDisposable
{
    public const int DefaultBufferFrames = 1024;
    private const int AkSuccess = 1;
    private const int AkFail = 2;
    private const int AkNoMoreData = 17;
    private const int AkDataReady = 45;
    private const int MaxNativeTailBlocks = 480; // ~10 seconds at 48 kHz / 1024 frames

    private readonly int sampleRate;
    private readonly int channelCount;
    private readonly uint channelConfig;
    private readonly float[] planarBuffer;
    private readonly nint pParam;
    private readonly nint pFx;
    private readonly nint pAllocator;
    private readonly nint pGlobalContext;
    private readonly nint pEffectContext;
    private readonly GCHandle stateHandle;
    private readonly NativeContextState state;
    private bool disposed;

    /// <summary>The game DLL this effect instance runs in.</summary>
    public MEGame Game { get; }

    /// <summary>The Wwise plugin ID running in the game DLL.</summary>
    public uint PluginId { get; }

    /// <summary>Estimated tail frames for callers that use fixed tail lengths.</summary>
    public int TailFrames { get; }

    /// <summary>Number of currently live native heap allocations held by this effect.</summary>
    internal int LiveAllocationCount => state.Allocations.Count;

    private NativeWwisePluginEffect(
        MEGame game,
        uint pluginId,
        int sampleRate,
        int channelCount,
        uint channelConfig,
        int tailFrames,
        nint pParam,
        nint pFx,
        nint pAllocator,
        nint pGlobalContext,
        nint pEffectContext,
        GCHandle stateHandle,
        NativeContextState state)
    {
        Game = game;
        PluginId = pluginId;
        this.sampleRate = sampleRate;
        this.channelCount = channelCount;
        this.channelConfig = channelConfig;
        TailFrames = tailFrames;
        this.pParam = pParam;
        this.pFx = pFx;
        this.pAllocator = pAllocator;
        this.pGlobalContext = pGlobalContext;
        this.pEffectContext = pEffectContext;
        this.stateHandle = stateHandle;
        this.state = state;
        planarBuffer = new float[DefaultBufferFrames * channelCount];
    }

    /// <summary>
    /// Creates a native Wwise effect instance from the converted LE2 or LE3 game DLL.
    /// </summary>
    public static NativeWwisePluginEffect Create(
        GameAudioModule module,
        uint pluginId,
        ReadOnlySpan<byte> rawParams,
        IReadOnlyDictionary<uint, byte[]> pluginMedia,
        int sampleRate,
        int channelCount,
        IPluginParams typedParams = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channelCount);

        if (!module.TryGetWwisePlugin(pluginId, out var reg))
            throw new NotSupportedException($"Plugin 0x{pluginId:X8} is not registered in {module.Game}.");
        if (reg.PluginType != 3)
            throw new NotSupportedException($"Plugin 0x{pluginId:X8} is not an effect plugin (type {reg.PluginType}).");
        if (reg.CreateEffectFunc == 0 || reg.CreateParamFunc == 0)
            throw new NotSupportedException($"Plugin 0x{pluginId:X8} has no factory functions in {module.Game}.");

        uint chConfig = MakeChannelConfig(channelCount);
        var state = new NativeContextState((uint)sampleRate, chConfig, DefaultBufferFrames);
        if (pluginMedia != null)
        {
            foreach (var (index, bytes) in pluginMedia)
            {
                if (bytes is { Length: > 0 })
                    state.AddMedia(index, bytes);
            }
        }

        GCHandle handle = GCHandle.Alloc(state);
        nint pAlloc = 0, pGctx = 0, pCtx = 0, pParam = 0, pFx = 0;

        try
        {
            pAlloc = AllocateHostObject(Vtables.AllocatorVtable, handle);
            pGctx = AllocateHostObject(Vtables.GlobalContextVtable, handle);
            pCtx = AllocateHostObject(Vtables.EffectContextVtable, handle);
            state.GlobalContextPtr = pGctx;

            var createParam = (delegate* unmanaged[Cdecl]<nint, nint>)reg.CreateParamFunc;
            var createFx = (delegate* unmanaged[Cdecl]<nint, nint>)reg.CreateEffectFunc;

            pParam = createParam(pAlloc);
            if (pParam == 0)
                throw new InvalidOperationException($"Native CreateParam failed for plugin 0x{pluginId:X8}.");

            nint* paramVtbl = *(nint**)pParam;
            var paramInit = (delegate* unmanaged[Cdecl]<nint, nint, void*, uint, int>)paramVtbl[3];
            int initParamResult;
            fixed (byte* pRaw = rawParams)
            {
                initParamResult = paramInit(pParam, pAlloc, rawParams.IsEmpty ? null : pRaw, (uint)rawParams.Length);
            }
            if (initParamResult != AkSuccess)
                throw new InvalidOperationException($"Native IAkPluginParam::Init failed with AKRESULT {initParamResult} for plugin 0x{pluginId:X8}.");

            pFx = createFx(pAlloc);
            if (pFx == 0)
                throw new InvalidOperationException($"Native CreateEffect failed for plugin 0x{pluginId:X8}.");

            nint* fxVtbl = *(nint**)pFx;
            var fxInit = (delegate* unmanaged[Cdecl]<nint, nint, nint, nint, AkAudioFormat*, int>)fxVtbl[6];
            var fxReset = (delegate* unmanaged[Cdecl]<nint, int>)fxVtbl[2];

            var fmt = new AkAudioFormat
            {
                SampleRate = (uint)sampleRate,
                ChannelConfig = chConfig,
                // 32-bit float, non-interleaved: uBitsPerSample=32 | uBlockAlign=4<<6 | uTypeID=2(AK_FLOAT)<<11 | uInterleaveID=1(AK_NONINTERLEAVED)<<13
                BitsAndType = 32u | (4u << 6) | (2u << 11) | (1u << 13)
            };

            int initFxResult = fxInit(pFx, pAlloc, pCtx, pParam, &fmt);
            if (initFxResult != AkSuccess)
                throw new NotSupportedException($"Native IAkInPlaceEffectPlugin::Init failed with AKRESULT {initFxResult} for plugin 0x{pluginId:X8}.");

            fxReset(pFx);

            int tailFrames = EstimateTailFrames(pluginId, typedParams, pluginMedia, sampleRate);
            return new NativeWwisePluginEffect(
                module.Game, pluginId, sampleRate, channelCount, chConfig, tailFrames,
                pParam, pFx, pAlloc, pGctx, pCtx, handle, state);
        }
        catch
        {
            CleanupNative(pFx, pParam, pAlloc, pGctx, pCtx, handle, state);
            throw;
        }
    }

    /// <summary>Processes an interleaved float buffer in place through the native game DLL plugin.</summary>
    public void Process(Span<float> interleaved)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (interleaved.IsEmpty)
            return;
        if (interleaved.Length % channelCount != 0)
            throw new ArgumentException($"Sample count ({interleaved.Length}) must be a multiple of channel count ({channelCount}).", nameof(interleaved));

        int totalFrames = interleaved.Length / channelCount;
        int frameOffset = 0;

        while (frameOffset < totalFrames)
        {
            int blockFrames = Math.Min(DefaultBufferFrames, totalFrames - frameOffset);
            ExecuteBlock(interleaved.Slice(frameOffset * channelCount, blockFrames * channelCount), blockFrames, AkDataReady, out _);
            frameOffset += blockFrames;
        }
    }

    /// <summary>
    /// Processes a final or tail block with <c>AK_NoMoreData</c>, allowing the native plugin to
    /// signal when its reverb/delay tail has finished ringing out.
    /// </summary>
    public void ProcessEndOfStream(Span<float> interleaved, int validInputFrames, out bool moreTail)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        int blockFrames = interleaved.Length / channelCount;
        if (blockFrames <= 0 || blockFrames > DefaultBufferFrames)
            throw new ArgumentOutOfRangeException(nameof(interleaved));

        int outState = ExecuteBlock(interleaved, validInputFrames, AkNoMoreData, out int outValidFrames);
        // Zero any trailing frames beyond what the plugin produced
        if (outValidFrames < blockFrames)
            interleaved.Slice(outValidFrames * channelCount).Clear();
        moreTail = outState == AkDataReady;
    }

    private int ExecuteBlock(Span<float> interleaved, int validInputFrames, int inputState, out int outValidFrames)
    {
        int totalBlockFrames = interleaved.Length / channelCount;
        int stride = DefaultBufferFrames;
        Array.Clear(planarBuffer);

        if (channelCount == 1)
        {
            interleaved[..validInputFrames].CopyTo(planarBuffer);
        }
        else
        {
            for (int f = 0; f < validInputFrames; f++)
            {
                int src = f * channelCount;
                for (int c = 0; c < channelCount; c++)
                    planarBuffer[c * stride + f] = interleaved[src + c];
            }
        }

        nint* fxVtbl = *(nint**)pFx;
        var fxExecute = (delegate* unmanaged[Cdecl]<nint, AkAudioBuffer*, void>)fxVtbl[7];

        int resultState;
        fixed (float* pPlanar = planarBuffer)
        {
            var buf = new AkAudioBuffer
            {
                Data = pPlanar,
                ChannelConfig = channelConfig,
                State = inputState,
                MaxFrames = (ushort)stride,
                ValidFrames = (ushort)validInputFrames
            };

            fxExecute(pFx, &buf);
            resultState = buf.State;
            outValidFrames = Math.Min(buf.ValidFrames, totalBlockFrames);
        }

        if (channelCount == 1)
        {
            planarBuffer.AsSpan(0, outValidFrames).CopyTo(interleaved);
        }
        else
        {
            for (int f = 0; f < outValidFrames; f++)
            {
                int dst = f * channelCount;
                for (int c = 0; c < channelCount; c++)
                    interleaved[dst + c] = planarBuffer[c * stride + f];
            }
        }

        return resultState;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        CleanupNative(pFx, pParam, pAllocator, pGlobalContext, pEffectContext, stateHandle, state);
        GC.SuppressFinalize(this);
    }

    ~NativeWwisePluginEffect()
    {
        if (!disposed)
        {
            disposed = true;
            CleanupNative(pFx, pParam, pAllocator, pGlobalContext, pEffectContext, stateHandle, state);
        }
    }

    private static void CleanupNative(
        nint pFx, nint pParam, nint pAlloc, nint pGctx, nint pCtx,
        GCHandle stateHandle, NativeContextState state)
    {
        try
        {
            if (pFx != 0 && pAlloc != 0)
            {
                nint* fxVtbl = *(nint**)pFx;
                var fxTerm = (delegate* unmanaged[Cdecl]<nint, nint, int>)fxVtbl[1];
                fxTerm(pFx, pAlloc);
            }
        }
        catch { /* ignore native teardown errors on disposal */ }

        try
        {
            if (pParam != 0 && pAlloc != 0)
            {
                nint* paramVtbl = *(nint**)pParam;
                var paramTerm = (delegate* unmanaged[Cdecl]<nint, nint, int>)paramVtbl[4];
                paramTerm(pParam, pAlloc);
            }
        }
        catch { /* ignore native teardown errors on disposal */ }

        state.DisposeAll();
        if (pCtx != 0) NativeMemory.Free((void*)pCtx);
        if (pGctx != 0) NativeMemory.Free((void*)pGctx);
        if (pAlloc != 0) NativeMemory.Free((void*)pAlloc);
        if (stateHandle.IsAllocated) stateHandle.Free();
    }

    private static uint MakeChannelConfig(int channels)
    {
        uint mask = channels switch
        {
            1 => 0x4u,      // SPEAKER_FRONT_CENTER
            2 => 0x3u,      // FL | FR
            3 => 0x7u,      // FL | FR | FC
            4 => 0x33u,     // FL | FR | BL | BR
            5 => 0x37u,     // FL | FR | FC | BL | BR
            6 => 0x3Fu,     // 5.1: FL | FR | FC | LFE | BL | BR
            8 => 0x63Fu,    // 7.1
            _ => 0u
        };
        uint configType = mask != 0 ? 1u : 0u; // 1 = AK_ChannelConfigType_Standard
        return ((uint)channels & 0xFFu) | (configType << 8) | (mask << 12);
    }

    private static int EstimateTailFrames(uint pluginId, IPluginParams typedParams, IReadOnlyDictionary<uint, byte[]> pluginMedia, int sampleRate)
    {
        // Prefer exact tail calculations from ported parameter models when available so playback duration matches.
        if (typedParams != null && IWwiseEffect.IsPorted(typedParams))
        {
            try
            {
                return IWwiseEffect.Create(typedParams, sampleRate, 1).TailFrames;
            }
            catch
            {
                // Fall through to generic heuristic.
            }
        }

        // Convolution Reverb (0x007F0003): estimate from IR media length if available, capped to 10s.
        if (pluginId == 0x007F0003)
        {
            if (pluginMedia != null && pluginMedia.TryGetValue(0, out var irBytes) && irBytes is { Length: > 44 })
            {
                // Rough conservative estimate: 16-bit mono/stereo IR or float IR -> cap at MaxNativeTailBlocks
                int est = Math.Clamp(irBytes.Length / 2, sampleRate / 2, MaxNativeTailBlocks * DefaultBufferFrames);
                return est;
            }
            return sampleRate * 2;
        }

        return 0;
    }

    private static nint AllocateHostObject(nint vtable, GCHandle stateHandle)
    {
        HostObject* obj = (HostObject*)NativeMemory.Alloc((nuint)sizeof(HostObject));
        obj->Vtable = vtable;
        obj->StateHandle = GCHandle.ToIntPtr(stateHandle);
        return (nint)obj;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HostObject
    {
        public nint Vtable;
        public nint StateHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AkAudioFormat
    {
        public uint SampleRate;
        public uint ChannelConfig;
        public uint BitsAndType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AkAudioBuffer
    {
        public void* Data;
        public uint ChannelConfig;
        public int State;
        public ushort MaxFrames;
        public ushort ValidFrames;
    }

    private sealed class NativeContextState
    {
        public uint SampleRate { get; }
        public uint ChannelConfig { get; }
        public ushort MaxBufferLength { get; }
        public nint GlobalContextPtr { get; set; }
        public ConcurrentDictionary<nint, nuint> Allocations { get; } = new();
        public Dictionary<uint, (nint Ptr, uint Size)> PinnedMedia { get; } = new();
        private uint randomState = 0x12345678u;

        public NativeContextState(uint sampleRate, uint channelConfig, ushort maxBufferLength)
        {
            SampleRate = sampleRate;
            ChannelConfig = channelConfig;
            MaxBufferLength = maxBufferLength;
        }

        public uint NextRandom()
        {
            randomState = unchecked(randomState * 1664525u + 1013904223u);
            return randomState;
        }

        public void AddMedia(uint index, byte[] bytes)
        {
            void* ptr = NativeMemory.AlignedAlloc((nuint)bytes.Length, 16);
            Marshal.Copy(bytes, 0, (nint)ptr, bytes.Length);
            PinnedMedia[index] = ((nint)ptr, (uint)bytes.Length);
        }

        public void DisposeAll()
        {
            foreach (var (ptr, _) in PinnedMedia.Values)
            {
                if (ptr != 0) NativeMemory.AlignedFree((void*)ptr);
            }
            PinnedMedia.Clear();

            foreach (var ptr in Allocations.Keys)
            {
                if (Allocations.TryRemove(ptr, out _))
                    NativeMemory.AlignedFree((void*)ptr);
            }
        }
    }

    private static NativeContextState GetState(nint thisPtr)
    {
        var obj = (HostObject*)thisPtr;
        return (NativeContextState)GCHandle.FromIntPtr(obj->StateHandle).Target;
    }

    private static class Vtables
    {
        public static readonly nint AllocatorVtable;
        public static readonly nint GlobalContextVtable;
        public static readonly nint EffectContextVtable;

        static Vtables()
        {
            // IAkPluginMemAlloc (6 slots)
            nint* alloc = (nint*)NativeMemory.Alloc(6, (nuint)sizeof(nint));
            alloc[0] = (nint)(delegate* unmanaged[Cdecl]<nint, void>)&NoOpDtor;
            alloc[1] = (nint)(delegate* unmanaged[Cdecl]<nint, nuint, void*>)&AllocMalloc;
            alloc[2] = (nint)(delegate* unmanaged[Cdecl]<nint, void*, void>)&AllocFree;
            alloc[3] = (nint)(delegate* unmanaged[Cdecl]<nint, nuint, nuint, void*>)&AllocMalign;
            alloc[4] = (nint)(delegate* unmanaged[Cdecl]<nint, void*, nuint, void*>)&AllocRealloc;
            alloc[5] = (nint)(delegate* unmanaged[Cdecl]<nint, void*, nuint, nuint, void*>)&AllocReallocAligned;
            AllocatorVtable = (nint)alloc;

            // IAkGlobalPluginContext (36 slots)
            nint* gctx = (nint*)NativeMemory.Alloc(36, (nuint)sizeof(nint));
            for (int i = 0; i < 36; i++)
                gctx[i] = (nint)(delegate* unmanaged[Cdecl]<nint, nint>)&ReturnZero;
            gctx[0] = (nint)(delegate* unmanaged[Cdecl]<nint, void>)&NoOpDtor;
            gctx[2] = (nint)(delegate* unmanaged[Cdecl]<nint, ushort>)&GctxGetMaxBufferLength;
            gctx[3] = (nint)(delegate* unmanaged[Cdecl]<nint, byte>)&ReturnTrue;
            gctx[4] = (nint)(delegate* unmanaged[Cdecl]<nint, uint>)&GctxGetSampleRate;
            gctx[8] = (nint)(delegate* unmanaged[Cdecl]<nint, int>)&ReturnAkSuccess;
            gctx[9] = (nint)(delegate* unmanaged[Cdecl]<nint, int>)&ReturnAkSuccess;
            gctx[28] = (nint)(delegate* unmanaged[Cdecl]<nint, uint>)&GctxGetRandom;
            gctx[33] = (nint)(delegate* unmanaged[Cdecl]<nint, uint>)&GctxGetSampleRate;
            gctx[34] = (nint)(delegate* unmanaged[Cdecl]<nint, uint>)&GctxGetSampleRate;
            gctx[35] = (nint)(delegate* unmanaged[Cdecl]<nint, ushort>)&GctxGetMaxBufferLength;
            GlobalContextVtable = (nint)gctx;

            // IAkEffectPluginContext (24 slots)
            nint* ctx = (nint*)NativeMemory.Alloc(24, (nuint)sizeof(nint));
            for (int i = 0; i < 24; i++)
                ctx[i] = (nint)(delegate* unmanaged[Cdecl]<nint, nint>)&ReturnZero;
            ctx[0] = (nint)(delegate* unmanaged[Cdecl]<nint, void>)&NoOpDtor;
            ctx[1] = (nint)(delegate* unmanaged[Cdecl]<nint, nint>)&CtxGlobalContext;
            ctx[3] = (nint)(delegate* unmanaged[Cdecl]<nint, uint*, uint*, int>)&CtxGetOutputId;
            ctx[4] = (nint)(delegate* unmanaged[Cdecl]<nint, uint, byte**, uint*, void>)&CtxGetPluginMedia;
            ctx[5] = (nint)(delegate* unmanaged[Cdecl]<nint, void**, uint*, void>)&CtxGetCustomGameData;
            ctx[6] = (nint)(delegate* unmanaged[Cdecl]<nint, int>)&ReturnAkFail;
            ctx[7] = (nint)(delegate* unmanaged[Cdecl]<nint, byte>)&ReturnFalse;
            ctx[8] = (nint)(delegate* unmanaged[Cdecl]<nint, int>)&ReturnAkFail;
            ctx[9] = (nint)(delegate* unmanaged[Cdecl]<nint, float>)&ReturnOneFloat;
            ctx[10] = (nint)(delegate* unmanaged[Cdecl]<nint, uint*, int>)&CtxGetParentChannelConfig;
            ctx[11] = (nint)(delegate* unmanaged[Cdecl]<nint, byte>)&ReturnFalse;
            ctx[12] = (nint)(delegate* unmanaged[Cdecl]<nint, byte>)&ReturnFalse;
            ctx[14] = (nint)(delegate* unmanaged[Cdecl]<nint, ushort>)&GctxGetMaxBufferLength;
            ctx[17] = (nint)(delegate* unmanaged[Cdecl]<nint, ushort>)&GctxGetMaxBufferLength;
            EffectContextVtable = (nint)ctx;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void NoOpDtor(nint thisPtr) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static nint ReturnZero(nint thisPtr) => 0;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static int ReturnAkSuccess(nint thisPtr) => AkSuccess;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static int ReturnAkFail(nint thisPtr) => AkFail;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static byte ReturnTrue(nint thisPtr) => 1;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static byte ReturnFalse(nint thisPtr) => 0;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static float ReturnOneFloat(nint thisPtr) => 1.0f;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void* AllocMalloc(nint thisPtr, nuint size)
        {
            nuint actual = size == 0 ? 16 : size;
            void* p = NativeMemory.AlignedAlloc(actual, 16);
            GetState(thisPtr).Allocations[(nint)p] = 16;
            return p;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void AllocFree(nint thisPtr, void* ptr)
        {
            if (ptr == null) return;
            GetState(thisPtr).Allocations.TryRemove((nint)ptr, out _);
            NativeMemory.AlignedFree(ptr);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void* AllocMalign(nint thisPtr, nuint size, nuint align)
        {
            nuint actualAlign = align < 16 ? 16 : align;
            // Ensure power of two
            if ((actualAlign & (actualAlign - 1)) != 0) actualAlign = 16;
            nuint actualSize = size == 0 ? actualAlign : size;
            void* p = NativeMemory.AlignedAlloc(actualSize, actualAlign);
            GetState(thisPtr).Allocations[(nint)p] = actualAlign;
            return p;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void* AllocRealloc(nint thisPtr, void* ptr, nuint size)
        {
            var st = GetState(thisPtr);
            nuint align = 16;
            if (ptr != null && st.Allocations.TryRemove((nint)ptr, out nuint prevAlign))
                align = prevAlign;
            nuint actual = size == 0 ? align : size;
            void* np = NativeMemory.AlignedRealloc(ptr, actual, align);
            st.Allocations[(nint)np] = align;
            return np;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void* AllocReallocAligned(nint thisPtr, void* ptr, nuint size, nuint align)
        {
            var st = GetState(thisPtr);
            if (ptr != null) st.Allocations.TryRemove((nint)ptr, out _);
            nuint actualAlign = align < 16 ? 16 : align;
            if ((actualAlign & (actualAlign - 1)) != 0) actualAlign = 16;
            nuint actualSize = size == 0 ? actualAlign : size;
            void* np = NativeMemory.AlignedRealloc(ptr, actualSize, actualAlign);
            st.Allocations[(nint)np] = actualAlign;
            return np;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static ushort GctxGetMaxBufferLength(nint thisPtr) => GetState(thisPtr).MaxBufferLength;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static uint GctxGetSampleRate(nint thisPtr) => GetState(thisPtr).SampleRate;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static uint GctxGetRandom(nint thisPtr) => GetState(thisPtr).NextRandom();

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static nint CtxGlobalContext(nint thisPtr) => GetState(thisPtr).GlobalContextPtr;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static int CtxGetOutputId(nint thisPtr, uint* outId, uint* outType)
        {
            if (outId != null) *outId = 0;
            if (outType != null) *outType = 0;
            return AkSuccess;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void CtxGetPluginMedia(nint thisPtr, uint mediaIndex, byte** outData, uint* outSize)
        {
            var st = GetState(thisPtr);
            if (st.PinnedMedia.TryGetValue(mediaIndex, out var entry))
            {
                if (outData != null) *outData = (byte*)entry.Ptr;
                if (outSize != null) *outSize = entry.Size;
            }
            else
            {
                if (outData != null) *outData = null;
                if (outSize != null) *outSize = 0;
            }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void CtxGetCustomGameData(nint thisPtr, void** outData, uint* outSize)
        {
            if (outData != null) *outData = null;
            if (outSize != null) *outSize = 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static int CtxGetParentChannelConfig(nint thisPtr, uint* outConfig)
        {
            if (outConfig != null) *outConfig = GetState(thisPtr).ChannelConfig;
            return AkSuccess;
        }
    }
}

/// <summary>
/// Creates <see cref="IWwiseEffect"/> instances using the converted native LE2/LE3 game DLL harness
/// when available, falling back cleanly to the managed C# ports if the game executable is absent.
/// </summary>
public static class NativeWwiseEffectFactory
{
    /// <summary>
    /// Creates an effect for a bank FX slot (supporting all 15 LE3 and 7 LE2 plugins via the native
    /// game DLL, including Convolution Reverb with embedded IR media and SoundSeed Impact).
    /// </summary>
    public static IWwiseEffect Create(
        MEGame game,
        uint pluginId,
        ReadOnlySpan<byte> rawParams,
        IReadOnlyDictionary<uint, byte[]> pluginMedia,
        int sampleRate,
        int channelCount,
        IPluginParams typedParams = null,
        bool preferNativeGameDll = true)
    {
        MEGame nativeGame = game switch
        {
            MEGame.LE2 => MEGame.LE2,
            MEGame.LE3 => MEGame.LE3,
            _ => MEGame.Unknown
        };

        if (preferNativeGameDll && nativeGame != MEGame.Unknown &&
            GameAudioDllHost.TryGetModule(nativeGame, out var module, out _) &&
            module.TryGetWwisePlugin(pluginId, out _))
        {
            return NativeWwisePluginEffect.Create(module, pluginId, rawParams, pluginMedia, sampleRate, channelCount, typedParams);
        }

        if (typedParams != null && IWwiseEffect.IsPorted(typedParams))
            return IWwiseEffect.Create(typedParams, sampleRate, channelCount);

        throw new NotSupportedException(
            $"Plugin 0x{pluginId:X8} requires the native {game} game DLL or a managed port.");
    }

    /// <summary>
    /// Creates an effect from strongly-typed <see cref="IPluginParams"/>, using the converted LE3/LE2
    /// game DLL when available and falling back to managed ports otherwise.
    /// </summary>
    public static IWwiseEffect CreateFromParams(
        IPluginParams settings,
        MEGame game,
        int sampleRate,
        int channelCount,
        bool preferNativeGameDll = true)
    {
        ArgumentNullException.ThrowIfNull(settings);

        uint pluginId = GetPluginIdForParams(settings);
        if (preferNativeGameDll && pluginId != 0)
        {
            // Prefer the target game's DLL; if Unknown or plugin is LE3-only (e.g. FutzBox), fall back to LE3 DLL.
            MEGame target = game is MEGame.LE2 or MEGame.LE3 ? game : MEGame.LE3;
            if (TryCreateNativeForParams(target, pluginId, settings, sampleRate, channelCount, out var native))
                return native;
            if (target == MEGame.LE2 && TryCreateNativeForParams(MEGame.LE3, pluginId, settings, sampleRate, channelCount, out native))
                return native;
        }

        return IWwiseEffect.Create(settings, sampleRate, channelCount);
    }

    private static bool TryCreateNativeForParams(
        MEGame game, uint pluginId, IPluginParams settings, int sampleRate, int channelCount, out IWwiseEffect effect)
    {
        effect = null;
        if (!GameAudioDllHost.TryGetModule(game, out var module, out _) || !module.TryGetWwisePlugin(pluginId, out _))
            return false;
        try
        {
            byte[] raw = PluginParamRegistry.Serialize(settings, 134u);
            effect = NativeWwisePluginEffect.Create(module, pluginId, raw, null, sampleRate, channelCount, settings);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static uint GetPluginIdForParams(IPluginParams settings) => settings switch
    {
        ParametricEqPluginParams => 0x00690003u,
        DelayPluginParams => 0x006A0003u,
        CompressorPluginParams => 0x006C0003u,
        ExpanderPluginParams => 0x006D0003u,
        PeakLimiterPluginParams => 0x006E0003u,
        MatrixReverbPluginParams => 0x00730003u,
        RoomVerbPluginParams => 0x00760003u,
        FlangerPluginParams => 0x007D0003u,
        GuitarDistortionPluginParams => 0x007E0003u,
        ConvolutionReverbPluginParams => 0x007F0003u,
        MeterPluginParams => 0x00810003u,
        TremoloPluginParams => 0x00830003u,
        McDspMl1PluginParams => 0x00671003u,
        McDspFutzBoxPluginParams => 0x006E1003u,
        _ => 0u
    };
}
