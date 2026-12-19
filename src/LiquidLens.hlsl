// Optical model shared with LiquidLens.cs. Positions are local to the face
// (DIPs), not the monitor. Keep the same sRGB 8.8 interpolation and truncation.
cbuffer Lens : register(b0)
{
    int2 origin; int2 crop;
    int2 size; int2 grid;
    float radius; uint tone; uint rotation; uint compare;
    int2 desktopSize; uint2 spare;
};
Texture2D<float4> desktop : register(t0);
RWTexture2D<uint> sharp : register(u0);
RWTexture2D<uint> mid : register(u1);
RWTexture2D<uint> frost : register(u2);
RWTexture2D<uint> tiles : register(u3);
RWTexture2D<uint> counters : register(u4);
RWTexture2D<unorm float4> image : register(u5);

uint3 RGB(uint v) { return (v >> uint3(16,8,0)) & 255; }
uint Pack(uint3 v) { return (v.x<<16) | (v.y<<8) | v.z; }
uint3 Mix(uint3 a,uint3 b,uint t) { return ((a*(256-t)+b*t)>>8); }
uint3 Source(int2 p)
{
    p=origin+min(crop-1,p);
    // Duplication supplies the unrotated buffer even for portrait outputs.
    if(rotation==2)p=int2(p.y,desktopSize.x-1-p.x);
    else if(rotation==3)p=desktopSize-1-p;
    else if(rotation==4)p=int2(desktopSize.y-1-p.y,p.x);
    return (uint3)round(255*desktop.Load(int3(p,0)).rgb);
}
uint3 SampleDesktop(int2 p)
{
    // Rational pixel centres avoid accumulating error on fractional DPI.
    int2 coord=(uint2)max(0,((2*p+1)*crop-size)*128)/(uint2)size;
    int2 a=min(crop-1,coord>>8);
    uint2 f=coord&255;
    return Mix(Mix(Source(a),Source(a+int2(1,0)),f.x),
               Mix(Source(a+int2(0,1)),Source(a+1),f.x),f.y);
}
groupshared uint4 partial[36];
[numthreads(6,6,1)]
void SampleTile(uint3 tid:SV_DispatchThreadID,uint3 block:SV_GroupID,uint i:SV_GroupIndex)
{
    int2 p=tid.xy;
    uint4 value=0;
    if(all(p<size)){
        uint3 c=SampleDesktop(p);
        uint packed=Pack(c);
        value=uint4(c,compare==0 || sharp[p]!=packed ? 1 : 0);
        sharp[p]=packed;
    }
    partial[i]=value;
    GroupMemoryBarrierWithGroupSync();
    if(i<6){
        [unroll] for(int j=6;j<36;j+=6) value+=partial[i+j];
        partial[i]=value;
    }
    GroupMemoryBarrierWithGroupSync();
    if(i==0){
        [unroll] for(int k=1;k<6;k++)value+=partial[k];
        int2 valid=min(6,size-p);
        mid[block.xy]=Pack(value.rgb/(uint)(valid.x*valid.y));
        // Stripe totals so even a tall card can't overflow a 32-bit counter.
        InterlockedAdd(counters[uint2(block.x%16,0)],54*value.r+183*value.g+19*value.b);
        if(value.w>0)InterlockedOr(counters[uint2(16,0)],1);
    }
}
uint3 Diffuse(uint3 a,uint3 b,uint3 c,uint3 d,uint3 e)
{
    return Mix(Mix(b,d,128),Mix(c,Mix(a,e,128),64),128);
}
int2 Bounded(int2 p) { return clamp(p,0,grid-1); }
[numthreads(8,8,1)]
void SoftenX(uint3 tid:SV_DispatchThreadID)
{
    int2 p=tid.xy;
    if(any(p>=grid))return;
    int2 dx=int2(1,0);
    frost[p]=Pack(Diffuse(RGB(mid[Bounded(p-2*dx)]),RGB(mid[Bounded(p-dx)]),RGB(mid[p]),
                          RGB(mid[Bounded(p+dx)]),RGB(mid[Bounded(p+2*dx)])));
}
[numthreads(8,8,1)]
void SoftenY(uint3 tid:SV_DispatchThreadID)
{
    int2 p=tid.xy;
    if(any(p>=grid))return;
    int2 dy=int2(0,1);
    uint3 soft=Diffuse(RGB(frost[Bounded(p-2*dy)]),RGB(frost[Bounded(p-dy)]),RGB(frost[p]),
                       RGB(frost[Bounded(p+dy)]),RGB(frost[Bounded(p+2*dy)]));
    tiles[p]=Pack(Mix(soft,RGB(mid[p]),49));
}
uint3 Field(float2 pos,bool medium)
{
    float2 q=max(0,(pos+.5)/6-.5);
    int2 a=(int2)q,b=min(a+1,grid-1);
    uint2 f=(uint2)(frac(q)*256);
    a=min(a,grid-1);
    int2 r=int2(b.x,a.y),d=int2(a.x,b.y);
    if(medium)return Mix(Mix(RGB(mid[a]),RGB(mid[r]),f.x),Mix(RGB(mid[d]),RGB(mid[b]),f.x),f.y);
    return Mix(Mix(RGB(tiles[a]),RGB(tiles[r]),f.x),Mix(RGB(tiles[d]),RGB(tiles[b]),f.x),f.y);
}
uint Channel(float2 pos,uint shift)
{
    float2 q=clamp(pos,0,size-1);
    int2 a=(int2)q,b=min(a+1,size-1);
    uint2 f=(uint2)(frac(q)*256);
    uint4 s=(uint4(sharp[a],sharp[int2(b.x,a.y)],sharp[int2(a.x,b.y)],sharp[b])>>shift)&255;
    uint2 rows=s.xz*(256-f.x)+s.yw*f.x;
    return (rows.x*(256-f.y)+rows.y*f.y)>>16;
}
float Bell(float x,float center,float width) { float t=(x-center)/width;return exp(-t*t); }
uint Byte(float x) {return (uint)round(255*x);}
uint3 Optics(int2 p)
{
    float2 inset=min(p,size-1-p)+.5;
    uint3 tint=Mix(255,0,tone);
    uint3 result=0;
    [branch] if(all(inset>=max(radius,32)))result=Mix(Field(p,false),tint,41);
    else {
        float2 delta=p+.5-size*.5;
        float2 n;
        float depth=min(inset.x,inset.y);
        if(all(inset<radius)){
            float2 d=radius-inset;
            float norm=length(d);
            depth=radius-norm;
            n=sign(delta)*d/max(norm,.00001);
        }
        else n=inset.y<=inset.x ? float2(0,sign(delta.y)) : float2(sign(delta.x),0);
        float side=n.x*n.x,corner=4*side*n.y*n.y;
        float wall=min(radius*.22,2.5+3.1*side+1.3*corner);
        float bevel=min(radius*.59,10+6*side+6*corner);
        float edge=smoothstep(0,1,1-depth/bevel);
        float bend=bevel*(.81+.14*corner)*edge*smoothstep(0,1,(depth+.8)/(wall*.75));
        float split=(.82+.67*corner)*edge*edge;
        float2 q=p-n*bend;
        uint3 c=Field(q,false);
        uint medium=Byte(.94*smoothstep(0,1,1-depth/(bevel+10)));
        if(medium>0)c=Mix(c,Field(q,true),medium);
        uint clear=Byte(.94*edge);
        [branch] if(clear>0)
            c=Mix(c,uint3(Channel(q-n*split,16),Channel(q,8),Channel(q+n*split,0)),clear);
        c=Mix(c,tint,41);
        if(depth>=-.5 && depth<bevel+4){
            float bottom=saturate(.5+.48*n.y-.12*n.x),top=1-bottom;
            float light=.78+.22*cos(delta.x*4/size.x+n.y*.7);
            float rim=Bell(depth,.85,.78);
            float occ=.34*top*rim+(.14*top+.035*side)*Bell(depth,wall*.65,wall*.63);
            float shine=.57*bottom*rim+(.055+.08*bottom+.09*top+.05*corner)*Bell(depth,wall*1.35,wall*1.45);
            c=Mix(c,RGB(0x39424b),Byte(light*occ));
            c=Mix(c,RGB(0xf3f9ff),Byte(light*shine)*(512-tone)/512);
        }
        result=c;
    }
    return result;
}
[numthreads(8,8,1)]
void Refract(uint3 tid:SV_DispatchThreadID)
{
    // Duplicate the last texel for linear filtering against the allocation gutter.
    if(any(tid.xy>(uint2)size))return;
    int2 p=min((int2)tid.xy,size-1);
    float2 d=max(0,radius-(min(p,size-1-p)+.5));
    float coverage=saturate(radius+.5-length(d));
    image[tid.xy]=float4(Optics(p)/255.0,1)*coverage;
}
