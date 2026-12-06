using System;
using System.Runtime.CompilerServices;
using ApolloMusic.Services;
using Dalamud.Bindings.ImGui;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace ApolloMusic.Windows;

/// <summary>
/// A texture on the game's own Direct3D 11 device that each new video frame is copied into, for ImGui to draw.
/// Made once per video size and written in place, rather than a new texture for every frame.
/// </summary>
public sealed unsafe class VideoTexture : IDisposable
{
    private ID3D11Device* device;
    private ID3D11DeviceContext* context;
    private ID3D11Texture2D* texture;
    private ID3D11ShaderResourceView* view;
    private bool failed;

    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>For ImGui.Image; empty until a frame has arrived.</summary>
    public ImTextureID Handle => this.view != null ? new ImTextureID((nint)this.view) : default;

    public bool HasFrame { get; private set; }

    /// <summary>Copies the newest frame in, if there is one. On the drawing thread only.</summary>
    public void Update(VideoFrames frames)
    {
        if (this.failed)
            return;
        if (this.texture == null || frames.Width != this.Width || frames.Height != this.Height)
        {
            this.Release();
            if (!this.Create(frames.Width, frames.Height))
            {
                this.failed = true;
                return;
            }
        }

        frames.UseNewFrame(this.Upload);
    }

    /// <summary>Forget the last picture (the stream stopped), keeping the texture for next time.</summary>
    public void Clear() => this.HasFrame = false;

    /// <summary>Gives back the texture and the references to the game's device taken in <see cref="Create"/>.</summary>
    public void Dispose()
    {
        this.Release();
        if (this.context != null)
            this.context->Release();
        if (this.device != null)
            this.device->Release();
        this.context = null;
        this.device = null;
    }

    private void Upload(nint pixels)
    {
        D3D11_MAPPED_SUBRESOURCE mapped;
        if (this.context->Map((ID3D11Resource*)this.texture, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped).FAILED)
            return;
        var rowBytes = (uint)this.Width * 4;
        var from = (byte*)pixels;
        var to = (byte*)mapped.pData;
        if (mapped.RowPitch == rowBytes)
        {
            Unsafe.CopyBlockUnaligned(to, from, rowBytes * (uint)this.Height);
        }
        else
        {
            for (var y = 0; y < this.Height; y++)
                Unsafe.CopyBlockUnaligned(to + (y * mapped.RowPitch), from + (y * rowBytes), rowBytes);
        }

        this.context->Unmap((ID3D11Resource*)this.texture, 0);
        this.HasFrame = true;
    }

    private bool Create(int width, int height)
    {
        try
        {
            if (this.device == null)
            {
                var unknown = (IUnknown*)Plugin.PluginInterface.UiBuilder.DeviceHandle;
                if (unknown == null)
                    return false;
                ID3D11Device* d;
                var iid = typeof(ID3D11Device).GUID;
                if (unknown->QueryInterface(&iid, (void**)&d).FAILED)
                    return false;
                this.device = d;
                ID3D11DeviceContext* c;
                d->GetImmediateContext(&c);
                this.context = c;
            }

            // BGRX: VLC's "RV32" frames are blue, green, red and a byte that isn't alpha, so it is ignored.
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8X8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
                BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
                CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
            };
            ID3D11Texture2D* tex;
            if (this.device->CreateTexture2D(&desc, null, &tex).FAILED)
                return false;

            var viewDesc = new D3D11_SHADER_RESOURCE_VIEW_DESC
            {
                Format = desc.Format,
                ViewDimension = D3D_SRV_DIMENSION.D3D11_SRV_DIMENSION_TEXTURE2D,
            };
            viewDesc.Texture2D.MostDetailedMip = 0;
            viewDesc.Texture2D.MipLevels = 1;
            ID3D11ShaderResourceView* srv;
            if (this.device->CreateShaderResourceView((ID3D11Resource*)tex, &viewDesc, &srv).FAILED)
            {
                tex->Release();
                return false;
            }

            this.texture = tex;
            this.view = srv;
            this.Width = width;
            this.Height = height;
            this.HasFrame = false;
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.Error(e, "Could not make the video texture");
            return false;
        }
    }

    private void Release()
    {
        if (this.view != null)
            this.view->Release();
        if (this.texture != null)
            this.texture->Release();
        this.view = null;
        this.texture = null;
        this.HasFrame = false;
    }
}
