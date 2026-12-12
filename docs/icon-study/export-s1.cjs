// Optional asset regeneration: node with @resvg/resvg-js. Normal builds use the checked-in ICOs.
const fs=require('fs'), path=require('path'), {Resvg}=require('@resvg/resvg-js')
const source=fs.readFileSync(path.join(__dirname,'S1.svg'),'utf8')
const sizes=[16,20,24,28,32,36,40,48,64,72,80,96,128,256]
function symbol(size,color){
 const weight=size<=16?3.4:size<=20?2.5:size<=24?2:size<=32?1.4:size<=48?.75:0
 return source.replace('fill="currentColor"', 'fill="'+color+'" stroke="'+color+'" stroke-linejoin="round" stroke-width="'+weight+'"')
}
function frame(n,color){
 const img=new Resvg(symbol(n,color),{fitTo:{mode:'width',value:n}}).render()
 if(n===256)return img.asPng()
 const rgba=img.pixels, stride=Math.ceil(n/32)*4
 const b=Buffer.alloc(40+n*n*4+n*stride)
 b.writeUInt32LE(40); b.writeUInt32LE(n,4); b.writeUInt32LE(n*2,8)
 b.writeUInt16LE(1,12); b.writeUInt16LE(32,14); b.writeUInt32LE(n*n*4,20)
 for(let y=0;y<n;y++)for(let x=0;x<n;x++){
  const i=((n-y-1)*n+x)*4, j=40+4*(y*n+x), a=rgba[i+3]
  if(a){b[j]=parseInt(color.slice(5),16); b[j+1]=parseInt(color.slice(3,5),16); b[j+2]=parseInt(color.slice(1,3),16); b[j+3]=a}
  else b[40+4*n*n+y*stride+(x>>3)]|=128>>(x%8)
 }
 return b
}
function ico(name,color){
 const h=Buffer.alloc(6+16*sizes.length)
 h.writeUInt16LE(1,2);h.writeUInt16LE(sizes.length,4)
 let off=h.length
 const data=sizes.map((n,i)=>{
  const v=6+16*i,b=frame(n,color)
  h[v]=h[v+1]=n%256;h.writeUInt16LE(1,v+4);h.writeUInt16LE(32,v+6)
  h.writeUInt32LE(b.length,v+8);h.writeUInt32LE(off,v+12);off+=b.length
  return b
 })
 fs.writeFileSync(path.join(__dirname,'../../src/',name),Buffer.concat([h,...data]))
}
ico('lens.ico','#414f77')
ico('lens-light.ico','#f4f6ff')
