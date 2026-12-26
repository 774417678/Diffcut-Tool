const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync('android/app/src/main/assets/large-textures.js','utf8');
for (const version of ['4.8.9','5.3.12']) {
    class Image { constructor(w,h) { this.width=w; this.height=h; } }
    class Canvas { getContext() { return {drawImage:(img,x,y,w,h)=>{this.drawn=[img,x,y,w,h];}}; } }
    class Decoded {constructor(){this.width=8192;this.height=512;}}
    class Texture { upload(s) { gl.last=s; return true; } }
    class Resource { upload(renderer,base,gpu,s) { renderer.gl.last=s||this.source; return true; } }
    const gl={MAX_TEXTURE_SIZE:1,TEXTURE_2D:2, UNPACK_PREMULTIPLY_ALPHA_WEBGL:3,
        getParameter:()=>4096,pixelStorei(){},texImage2D(...a){this.last=a[5];}};
    const PIXI={VERSION:version,glCore:{GLTexture:Texture},resources:{BaseImageResource:Resource},ALPHA_MODES:{UNPACK:1}};
    vm.runInNewContext(source,{PIXI,window:{PIXI},HTMLImageElement:Image,HTMLCanvasElement:Canvas,ImageBitmap:Decoded,console,
        document:{createElement:()=>new Canvas()}});
    function upload(s,target=gl.TEXTURE_2D) {
        const texture=new Texture(); texture.gl=gl;
        const logical={width:s.width,height:s.height,target};
        if(version.startsWith('4'))texture.upload(s);
        else {const r=new Resource();r.source=s;logical.resource=r;r.upload({gl},logical,texture);}
        assert.equal(logical.width,s.width);assert.equal(logical.height,s.height);
        return gl.last;
    }
    const small=new Image(600,400);assert.equal(upload(small),small);
    const big=new Image(512,8192), fitted=upload(big);
    assert.ok(fitted instanceof Canvas);assert.equal(fitted.width,256);assert.equal(fitted.height,4096);
    assert.deepEqual(fitted.drawn,[big,0,0,256,4096]);assert.equal(big.height,8192);
    assert.equal(upload(new Decoded()).width,4096);
    const huge=new Canvas();huge.width=16384;huge.height=16384;
    const bounded=upload(huge);assert.ok(bounded.width*bounded.height<=8388608);
    if(version.startsWith('5'))assert.equal(upload(big,77),big);
}
