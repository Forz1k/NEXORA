'use strict';
const assert=require('node:assert/strict');
let next=1;
function make(type){
  const n={type,id:String(next++),name:type,children:[],width:100,height:100,x:0,y:0,
    resize(w,h){assert(w>0&&h>0);this.width=w;this.height=h;},
    resizeWithoutConstraints(w,h){this.resize(w,h);},
    appendChild(o){if(o.parent)o.parent.children=o.parent.children.filter(x=>x!==o);this.children.push(o);o.parent=this;},
    setBoundVariable(k,v){assert(v.id);(this.boundVariables??={})[k]=v.id;},
    findOne(p){return all(this).slice(1).find(p);},
    createInstance(){const g=this.clone();g.type='INSTANCE';return g;},
    clone(){const g=make(this.type);for(const k of Object.keys(this))if(!['children','id','parent'].includes(k))g[k]=this[k];for(const c of this.children)g.appendChild(c.clone());return g;},
    async setReactionsAsync(r){assert(r.every(x=>x.actions[0].destinationId));this.reactions=r;}
  };return n;
}
function all(n){return [n,...n.children.flatMap(all)];}
global.__NEXORA_TEST__=true;
let page=make('PAGE'),doc=make('DOCUMENT'),col=[],vars=[];
doc.appendChild(page);
const makeAt=(kind)=>{const n=make(kind);page.appendChild(n);return n;};
global.figma={
 root:doc, viewport:{scrollAndZoomIntoView(list){assert.equal(list.length,1);}},
 createPage(){if(doc.children.length>=3)throw new Error('max 3 pages');const n=make('PAGE');doc.appendChild(n);return n;},
 async setCurrentPageAsync(n){page=n;},
 async listAvailableFontsAsync(){return ['Regular','Medium','Semi Bold','Bold'].map(style=>({fontName:{family:'Inter',style}}));},
 async loadFontAsync(s){assert(s.family&&s.style);},
 createSection(){return makeAt('SECTION');},createRectangle(){return makeAt('RECTANGLE');},
 createFrame(){return makeAt('FRAME');},createText(){return makeAt('TEXT');},createComponent(){return makeAt('COMPONENT');},
 createNodeFromSvg(xml){assert(xml.startsWith('<svg'));const node=makeAt('FRAME');node.appendChild(make('VECTOR'));return node;},
 combineAsVariants(nodes,p){const n=make('COMPONENT_SET');p.appendChild(n);for(const v of nodes)n.appendChild(v);return n;},
 closePlugin(s){assert(s.includes('17 разделов'));},
 variables:{
 createVariableCollection(name){const x={name,id:'c'+next++,defaultModeId:'d',renameMode(){}};col.push(x);return x;},
 createVariable(name,c,type){assert(c.id);const v={name,id:'v'+next++,type,setValueForMode(k,val){this.value=val;}};vars.push(v);return v;},
 setBoundVariableForPaint(p,_role,v){return {...p,boundVariables:{color:v.id}};},
 async getLocalVariableCollectionsAsync(){return col;},
 async getLocalVariablesAsync(){return vars;}
 }};
const {run,SECTIONS}=require('./code.js');
(async()=>{
 const summary=await run(),nodes=all(doc);
 assert.deepEqual(doc.children.map(x=>x.name),['01 · Foundation','02 · Screens','03 · Prototypes & Handoff']);
 assert.equal(summary.sections,17);
 assert.equal(summary.themeScreens,20);
 assert.equal(summary.variables,32);
 assert.equal(summary.motionLinks,13);
 assert.equal(nodes.filter(n=>n.type==='COMPONENT_SET').length,4);
 assert(nodes.filter(n=>n.type==='INSTANCE').length>300);
 assert(nodes.filter(n=>n.type==='TEXT').length>300);
 assert(nodes.filter(n=>n.type==='VECTOR').length>60);
 assert(nodes.filter(n=>n.layoutMode).length>300);
 for(const s of SECTIONS)assert(nodes.some(n=>n.type==='SECTION'&&n.name===s),s);
 for(const t of nodes.filter(n=>n.type==='SECTION'))assert(t.children.length>0,t.name);
 const before=nodes.length;
 await assert.rejects(run,/пустой черновик/);
 assert.equal(all(doc).length,before);
 console.log('Mock API pass:',JSON.stringify({...summary,instances:nodes.filter(n=>n.type==='INSTANCE').length,nodeCount:nodes.length}));
})().catch(e=>{console.error(e);process.exitCode=1;});
