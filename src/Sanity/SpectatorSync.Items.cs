using System.Collections.Generic;
using UnityEngine;

namespace Sanity;

internal static partial class SpectatorSync
{
    // Spectator item hiding (visual + audio + scan node only; never colliders).

    private static void HideItem(ulong netId)
    {
        if (HiddenItems.ContainsKey(netId))
        {
            return;
        }
        GrabbableObject? item = FindNetworkObject<GrabbableObject>(netId);
        if (item == null)
        {
            return;
        }
        HiddenItemState state = new HiddenItemState();
        HideItemParts(item, state);
        ScanNodeProperties? node = item.GetComponentInChildren<ScanNodeProperties>();
        if (node != null && node.gameObject != item.gameObject && node.gameObject.activeSelf)
        {
            state.ScanNode = node.gameObject;
            state.ScanNode.SetActive(false);
        }
        HiddenItems[netId] = state;
    }

    private static void HideItemParts(GrabbableObject item, HiddenItemState state)
    {
        foreach (Renderer renderer in item.GetComponentsInChildren<Renderer>())
        {
            if (renderer.enabled && !state.Renderers.Contains(renderer))
            {
                renderer.enabled = false;
                state.Renderers.Add(renderer);
            }
        }
        foreach (Light light in item.GetComponentsInChildren<Light>())
        {
            if (light.enabled && !state.Lights.Contains(light))
            {
                light.enabled = false;
                state.Lights.Add(light);
            }
        }
        foreach (AudioSource source in item.GetComponentsInChildren<AudioSource>())
        {
            if (!source.mute && !state.Muted.Contains(source))
            {
                source.mute = true;
                state.Muted.Add(source);
            }
        }
    }

    private static void MaintainHiddenItems()
    {
        foreach (KeyValuePair<ulong, HiddenItemState> pair in HiddenItems)
        {
            HiddenItemState state = pair.Value;
            foreach (Renderer renderer in state.Renderers)
            {
                if (renderer != null && renderer.enabled)
                {
                    renderer.enabled = false;
                }
            }
            foreach (Light light in state.Lights)
            {
                if (light != null && light.enabled)
                {
                    light.enabled = false;
                }
            }
        }
    }

    private static void RestoreItem(ulong netId)
    {
        if (!HiddenItems.TryGetValue(netId, out HiddenItemState state))
        {
            return;
        }
        HiddenItems.Remove(netId);
        RestoreItemState(state);
    }

    private static void RestoreItemState(HiddenItemState state)
    {
        foreach (Renderer renderer in state.Renderers)
        {
            if (renderer != null)
            {
                renderer.enabled = true;
            }
        }
        foreach (Light light in state.Lights)
        {
            if (light != null)
            {
                light.enabled = true;
            }
        }
        foreach (AudioSource source in state.Muted)
        {
            if (source != null)
            {
                source.mute = false;
            }
        }
        if (state.ScanNode != null)
        {
            state.ScanNode.SetActive(true);
        }
    }
}
