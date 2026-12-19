using System.Collections.Generic;
using UnityEngine;

namespace Sanity;

internal static partial class SpectatorSync
{
    private static readonly List<Renderer> ScratchRenderers = new List<Renderer>(16);
    private static readonly List<Light> ScratchLights = new List<Light>(8);
    private static readonly List<AudioSource> ScratchSources = new List<AudioSource>(8);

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
        item.GetComponentsInChildren(ScratchRenderers);
        for (int i = 0; i < ScratchRenderers.Count; i++)
        {
            Renderer renderer = ScratchRenderers[i];
            if (renderer.enabled && !state.Renderers.Contains(renderer))
            {
                renderer.enabled = false;
                state.Renderers.Add(renderer);
            }
        }
        ScratchRenderers.Clear();

        item.GetComponentsInChildren(ScratchLights);
        for (int i = 0; i < ScratchLights.Count; i++)
        {
            Light light = ScratchLights[i];
            if (light.enabled && !state.Lights.Contains(light))
            {
                light.enabled = false;
                state.Lights.Add(light);
            }
        }
        ScratchLights.Clear();

        item.GetComponentsInChildren(ScratchSources);
        for (int i = 0; i < ScratchSources.Count; i++)
        {
            AudioSource source = ScratchSources[i];
            if (!source.mute && !state.Muted.Contains(source))
            {
                source.mute = true;
                state.Muted.Add(source);
            }
        }
        ScratchSources.Clear();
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
