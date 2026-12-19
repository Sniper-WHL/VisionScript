using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace MouseStudio
{
    // One Desktop Duplication session, confined to the playback/capture worker.
    // Bind only the COM methods we use so the portable EXE needs no native helper DLL.
    internal sealed class DxgiScreen : IDisposable
    {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct OutputInfo
        {
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
            public int Left,Top,Right,Bottom,Attached,Rotation;
            public IntPtr Monitor;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct FrameInfo
        {
            public long LastPresentTime,LastMouseUpdateTime;
            public uint AccumulatedFrames,RectsCoalesced,ProtectedContentMaskedOut;
            public int PointerX,PointerY,PointerVisible;
            public uint TotalMetadataBufferSize,PointerShapeBufferSize;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct TextureInfo
        {
            public int Width,Height,MipLevels,ArraySize,Format,SampleCount,SampleQuality;
            public int Usage,BindFlags,CpuAccessFlags,MiscFlags;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Mapped { public IntPtr Data; public int Pitch,DepthPitch; }

        [DllImport("dxgi.dll",ExactSpelling=true)]
        private static extern int CreateDXGIFactory1(ref Guid iid,out IntPtr factory);
        [DllImport("d3d11.dll",ExactSpelling=true)]
        private static extern int D3D11CreateDevice(IntPtr adapter,int type,IntPtr software,uint flags,
            IntPtr levels,uint levelCount,uint sdk,out IntPtr device,out int level,out IntPtr context);

        private delegate int Enumerate(IntPtr self,uint index,out IntPtr item);
        private delegate int Describe(IntPtr self,out OutputInfo info);
        private delegate int Duplicate(IntPtr self,IntPtr device,out IntPtr session);
        private delegate int Acquire(IntPtr self,uint wait,out FrameInfo info,out IntPtr resource);
        private delegate int ReleaseFrame(IntPtr self);
        private delegate void GetTextureInfo(IntPtr self,out TextureInfo desc);
        private delegate int CreateTexture(IntPtr self,ref TextureInfo desc,IntPtr initial,out IntPtr texture);
        private delegate void CopyResource(IntPtr self,IntPtr destination,IntPtr source);
        private delegate int Map(IntPtr self,IntPtr texture,uint subresource,uint mode,uint flags,out Mapped data);
        private delegate void Unmap(IntPtr self,IntPtr texture,uint subresource);

        private static T Method<T>(IntPtr instance,int slot) where T:class
        {
            var ptr=Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance),slot*IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(ptr,typeof(T));
        }
        private static void Release(ref IntPtr item)
        {
            if (item!=IntPtr.Zero) { Marshal.Release(item); item=IntPtr.Zero; }
        }
        private static void Check(int hr)
        {
            if (hr<0) throw new COMException("DXGI 取图失败",hr);
        }
        private const int NotFound=unchecked((int)0x887A0002);
        private const int WaitTimeout=unchecked((int)0x887A0027);
        private IntPtr device,context,session,texture;
        private readonly Rectangle bounds;
        private bool valid;
        public bool Masked { get; private set; }

        public DxgiScreen(Rectangle bounds)
        {
            this.bounds=bounds;
            try { Open(); }
            catch { Dispose(); throw; }
        }

        private void Open()
        {
            var factoryId=new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            IntPtr factory=IntPtr.Zero,adapter=IntPtr.Zero,output=IntPtr.Zero,output1=IntPtr.Zero;
            try
            {
                Check(CreateDXGIFactory1(ref factoryId,out factory));
                var adapters=Method<Enumerate>(factory,12); // EnumAdapters1
                for(uint i=0;;i++)
                {
                    int hr=adapters(factory,i,out adapter);
                    if(hr==NotFound) break;
                    Check(hr);
                    var outputs=Method<Enumerate>(adapter,7); // EnumOutputs
                    for(uint j=0;;j++)
                    {
                        hr=outputs(adapter,j,out output);
                        if(hr==NotFound) break;
                        Check(hr);
                        OutputInfo desc;
                        Check(Method<Describe>(output,7)(output,out desc));
                        if(desc.Attached!=0 && desc.Rotation<=1 &&
                           Rectangle.FromLTRB(desc.Left,desc.Top,desc.Right,desc.Bottom)==bounds)
                        {
                            var outputId=new Guid("00cddea8-939b-4b83-a340-a685226666cc"); // IDXGIOutput1
                            Check(Marshal.QueryInterface(output,ref outputId,out output1));
                            int level;
                            Check(D3D11CreateDevice(adapter,0,IntPtr.Zero,0,IntPtr.Zero,0,7,out device,out level,out context));
                            Check(Method<Duplicate>(output1,22)(output1,device,out session));
                            return;
                        }
                        Release(ref output);
                    }
                    Release(ref adapter);
                }
                throw new NotSupportedException("此显示器不支持直接取图。");
            }
            finally { Release(ref output1); Release(ref output); Release(ref adapter); Release(ref factory); }
        }

        private void Update(IntPtr resource)
        {
            var id=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); // ID3D11Texture2D
            IntPtr source=IntPtr.Zero;
            try
            {
                Check(Marshal.QueryInterface(resource,ref id,out source));
                TextureInfo desc;
                Method<GetTextureInfo>(source,10)(source,out desc);
                if (desc.Width!=bounds.Width || desc.Height!=bounds.Height ||
                    desc.Format!=87 || desc.MipLevels!=1 || desc.ArraySize!=1 || desc.SampleCount!=1)
                    throw new NotSupportedException("全屏画面尺寸或格式已变化。");
                if (texture==IntPtr.Zero)
                {
                    desc.Usage=3; // D3D11_USAGE_STAGING
                    desc.CpuAccessFlags=0x20000; // D3D11_CPU_ACCESS_READ
                    desc.BindFlags=desc.MiscFlags=0;
                    Check(Method<CreateTexture>(device,5)(device,ref desc,IntPtr.Zero,out texture));
                }
                Method<CopyResource>(context,47)(context,texture,source);
                valid=true;
            }
            finally { Release(ref source); }
        }

        public bool Read(Rectangle area,int[] pixels,CancellationToken token,int waitMs)
        {
            if(session==IntPtr.Zero) throw new ObjectDisposedException("DxgiScreen");
            if(!bounds.Contains(area) || area.Width<1 || area.Height<1 || (long)area.Width*area.Height>pixels.Length)
                throw new ArgumentException("取图范围超出了当前显示器。");
            var clock=System.Diagnostics.Stopwatch.StartNew();
            for(;;)
            {
                token.ThrowIfCancellationRequested();
                FrameInfo info;
                IntPtr resource;
                int hr=Method<Acquire>(session,8)(session,(uint)Math.Min(40,Math.Max(0,waitMs-clock.ElapsedMilliseconds)),out info,out resource);
                if(hr==WaitTimeout)
                {
                    // No desktop update since the last frame. Never reuse data across a lost session.
                    if(valid) break;
                    if(clock.ElapsedMilliseconds>=waitMs) return false;
                    continue;
                }
                Check(hr);
                try
                {
                    valid=false;
                    // DXGI has already blanked protected pixels. Use precisely this
                    // surface, without trying to recover the masked part via another API.
                    if(info.LastPresentTime!=0 || texture==IntPtr.Zero || info.ProtectedContentMaskedOut!=0)
                        Masked=info.ProtectedContentMaskedOut!=0;
                    Update(resource);
                }
                finally
                {
                    Release(ref resource);
                    Check(Method<ReleaseFrame>(session,14)(session));
                }
                break;
            }
            token.ThrowIfCancellationRequested();
            Mapped mapped;
            Check(Method<Map>(context,14)(context,texture,0,1,0,out mapped));
            try
            {
                if(mapped.Pitch<bounds.Width*4 || mapped.Data==IntPtr.Zero) throw new InvalidOperationException("无法读取全屏图像。");
                var first=IntPtr.Add(mapped.Data,checked((area.Top-bounds.Top)*mapped.Pitch+(area.Left-bounds.Left)*4));
                if(mapped.Pitch==area.Width*4) Marshal.Copy(first,pixels,0,area.Width*area.Height);
                else for(int y=0;y<area.Height;y++)
                    Marshal.Copy(IntPtr.Add(first,checked(y*mapped.Pitch)),pixels,y*area.Width,area.Width);
                return true;
            }
            finally { Method<Unmap>(context,15)(context,texture,0); }
        }

        public void Dispose()
        {
            valid=false;
            Release(ref texture); Release(ref session); Release(ref context); Release(ref device);
        }
    }
}
