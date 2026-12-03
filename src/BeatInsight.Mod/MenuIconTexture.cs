using System.IO;
using BeatInsight.Core;
using UnityEngine;

namespace BeatInsight.Mod;

internal static class MenuIconTexture
{
    static Texture2D? atlas;

    internal static Texture Get()
    {
        if(atlas!=null)return atlas;
        using var stream=typeof(MenuIconTexture).Assembly.GetManifestResourceStream("BeatInsight.MenuIcons.png")
            ??throw new InvalidDataException("Embedded icon atlas is missing.");
        using var buffer=new MemoryStream();
        stream.CopyTo(buffer);
        var texture=new Texture2D(2,2,TextureFormat.RGBA32,false) {wrapMode=TextureWrapMode.Clamp};
        if(!ImageConversion.LoadImage(texture,buffer.ToArray(),markNonReadable:true))
        {
            Object.Destroy(texture);
            throw new InvalidDataException("Embedded icon atlas is invalid.");
        }
        atlas=texture;
        return atlas;
    }

    internal static Vector2 Uv(MenuIcon? icon,DrawPoint point)
    {
        if(!icon.HasValue)return new Vector2(.875f,.25f); // White tile for solid geometry.
        int tile=(int)icon.Value;
        return new Vector2((tile%4*128+4+point.X*120)/512,
            1-(tile/4*128+4+(1-point.Y)*120)/256);
    }

    internal static void Clear()
    {
        if(atlas!=null)Object.Destroy(atlas);
        atlas=null;
    }
}
