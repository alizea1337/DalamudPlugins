using System;
using System.Linq;

namespace Provenance.Core.Game;

/// <summary>Small helpers so a missing or unloaded plugin never throws into the run.</summary>
internal static class Ipc
{
    public static bool IsLoaded(string internalName)
        => Services.PluginInterface.InstalledPlugins.Any(p => p.InternalName == internalName && p.IsLoaded);

    public static T? Func<T>(string name, T? fallback = default)
    {
        try { return Services.PluginInterface.GetIpcSubscriber<T>(name).InvokeFunc(); }
        catch (Exception e)
        {
            Services.Log.Verbose("IPC {Name} failed: {Message}", name, e.Message);
            return fallback;
        }
    }

    /// <summary>
    /// Like <see cref="Func{T}"/>, but says whether the plugin answered: one that's loaded may not offer the call
    /// (yet, or any more), and a fallback can't be told from its answer.
    /// </summary>
    public static bool TryFunc<T>(string name, out T? value)
    {
        try
        {
            value = Services.PluginInterface.GetIpcSubscriber<T>(name).InvokeFunc();
            return true;
        }
        catch (Exception e)
        {
            Services.Log.Verbose("IPC {Name} failed: {Message}", name, e.Message);
            value = default;
            return false;
        }
    }

    public static TR? Func<T1, TR>(string name, T1 arg, TR? fallback = default)
    {
        try { return Services.PluginInterface.GetIpcSubscriber<T1, TR>(name).InvokeFunc(arg); }
        catch (Exception e)
        {
            Services.Log.Verbose("IPC {Name} failed: {Message}", name, e.Message);
            return fallback;
        }
    }

    public static TR? Func<T1, T2, T3, TR>(string name, T1 a, T2 b, T3 c, TR? fallback = default)
    {
        try { return Services.PluginInterface.GetIpcSubscriber<T1, T2, T3, TR>(name).InvokeFunc(a, b, c); }
        catch (Exception e)
        {
            Services.Log.Verbose("IPC {Name} failed: {Message}", name, e.Message);
            return fallback;
        }
    }

    public static TR? Func<T1, T2, TR>(string name, T1 a, T2 b, TR? fallback = default)
    {
        try { return Services.PluginInterface.GetIpcSubscriber<T1, T2, TR>(name).InvokeFunc(a, b); }
        catch (Exception e)
        {
            Services.Log.Verbose("IPC {Name} failed: {Message}", name, e.Message);
            return fallback;
        }
    }

    public static bool Action(string name)
    {
        try { Services.PluginInterface.GetIpcSubscriber<object>(name).InvokeAction(); return true; }
        catch (Exception e)
        {
            Services.Log.Warning("IPC {Name} failed: {Message}", name, e.Message);
            return false;
        }
    }

    public static bool Action<T1>(string name, T1 arg)
    {
        try { Services.PluginInterface.GetIpcSubscriber<T1, object>(name).InvokeAction(arg); return true; }
        catch (Exception e)
        {
            Services.Log.Warning("IPC {Name} failed: {Message}", name, e.Message);
            return false;
        }
    }
}
