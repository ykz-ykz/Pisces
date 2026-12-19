// Optional asset regeneration: node with @resvg/resvg-js. Normal builds use the checked-in ICOs.
const fs=require('fs'), path=require('path'), {Resvg}=require('@resvg/resvg-js')
const source=fs.readFileSync(path.join(__dirname,'S1.svg'),'utf8').trim()
const sizes=[16,20,24,28,32,36,40,48,56,64,72,80,96,128,256]
function symbol(size,color,tile){
 const weight=size<=16?3.4:size<=24?2.8:size<=36?1.9:1.15
 const scale=tile ? .88 : 1.07
 const paper=tile?'<rect x="1" y="1" width="98" height="98" rx="24" fill="#F8F7F2" stroke="#121211" stroke-opacity=".094" stroke-width="2"/>':''
 return source.replace('<g fill="currentColor">',paper+
   `<g transform="translate(50 50) scale(${scale}) translate(-50 -50)" fill="${color}" stroke="${color}" stroke-linejoin="round" stroke-width="${weight}">`)
}
function frame(n,color,tile){
 const samples=n<128?4:1
 const img=new Resvg(symbol(n,color,tile),{fitTo:{mode:'width',value:n*samples}}).render()
 if(n===256)return img.asPng()
 const rgba=img.pixels, stride=Math.ceil(n/32)*4
 const b=Buffer.alloc(40+n*n*4+n*stride)
 b.writeUInt32LE(40); b.writeUInt32LE(n,4); b.writeUInt32LE(n*2,8)
 b.writeUInt16LE(1,12); b.writeUInt16LE(32,14); b.writeUInt32LE(n*n*4,20)
 for(let y=0;y<n;y++)for(let x=0;x<n;x++){
  // Average in premultiplied RGBA, then store straight BGRA in the ICO bitmap.
  let r=0,g=0,blue=0,alpha=0
  for(let dy=0;dy<samples;dy++)for(let dx=0;dx<samples;dx++){
   const i=(((n-y-1)*samples+dy)*img.width+x*samples+dx)*4
   r+=rgba[i]; g+=rgba[i+1]; blue+=rgba[i+2]; alpha+=rgba[i+3]
  }
  const j=40+4*(y*n+x), a=Math.round(alpha/(samples*samples))
  if(a){b[j]=Math.round(blue*255/alpha); b[j+1]=Math.round(g*255/alpha); b[j+2]=Math.round(r*255/alpha); b[j+3]=a}
  else b[40+4*n*n+y*stride+(x>>3)]|=128>>(x%8)
 }
 return b
}
function ico(name,color,tile=false){
 const frames=tile?sizes:sizes.filter(n=>n<=64)
 const h=Buffer.alloc(6+16*frames.length)
 h.writeUInt16LE(1,2);h.writeUInt16LE(frames.length,4)
 let off=h.length
 const data=frames.map((n,i)=>{
  const v=6+16*i,b=frame(n,color,tile)
  h[v]=h[v+1]=n%256;h.writeUInt16LE(1,v+4);h.writeUInt16LE(32,v+6)
  h.writeUInt32LE(b.length,v+8);h.writeUInt32LE(off,v+12);off+=b.length
  return b
 })
 fs.writeFileSync(path.join(__dirname,'../../src/',name),Buffer.concat([h,...data]))
}
fs.writeFileSync(path.join(__dirname,'S1-B.svg'),symbol(100,'#111412',true)+'\n')
ico('lens.ico','#111412',true)
ico('lens-dark.ico','#111412')
ico('lens-light.ico','#ffffff')
