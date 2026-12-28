// Production route code + local stub DOM/fetch: interaction checks, not a browser or host session.
const assert=require("node:assert/strict"),fs=require("node:fs"),path=require("node:path"),vm=require("node:vm");
const elements=new Map(),events={},calls=[];
function elem(key){if(!elements.has(key))elements.set(key,{hidden:true,disabled:false,attrs:{},
 textContent:"",value:"",focus(){this.focused=true},setAttribute(n,v){this.attrs[n]=v},removeAttribute(n){delete this.attrs[n]},
 addEventListener(n,f){this[n]=f},querySelector(){return null}});
 return elements.get(key)}
const ctx=vm.createContext({document:{getElementById:elem},window:{isSecureContext:true,addEventListener(n,f){events[n]=f}},
 fetch:(url,init)=>new Promise(resolve=>calls.push({url,init,resolve})),setTimeout:()=>1,clearTimeout(){},Date,AbortSignal:{timeout(){}}});
vm.runInContext(fs.readFileSync(path.join(__dirname,"../../src/Nexora.Connect/Web/ui.js"),"utf8"),ctx);
const run=s=>vm.runInContext(s,ctx),click=id=>elem(id).onclick(),
 response=(name,payload)=>{const entry=calls.shift();assert.equal(entry?.url,"/v1/"+name);entry.resolve({ok:true,status:200,json:async()=>payload})};
async function state(caps){const request=run("status(epoch)");response("status",{device:"Local test",uptimeSeconds:3,capabilities:caps});await request}
(async()=>{
 run('reset("");');
 for(const k of ["home","files","appearance","connection"])assert(elem("nav-"+k).disabled);
 run('session="test-fixture";');await state([]);assert(!elem("nav-home").disabled);assert(elem("nav-files").disabled);
 assert(elem("quick-files").hidden&&elem("quick-appearance").disabled&&!elem("quick-connection").hidden);
 click("quick-files");assert(!elem("panel-home").hidden);
 click("nav-files");assert(!elem("panel-home").hidden&&elem("panel-files").hidden);await click("transferstart");
 click("nav-appearance");await click("previewstart");assert.equal(calls.length,0);
 await state(["connect.synthetic-transfer","connect.synthetic-night-preview","connect.coarse-monitor"]);
 assert(!elem("nav-files").disabled&&!elem("nav-appearance").disabled);assert(!elem("quick-files").hidden&&elem("grant-files").textContent==="По разрешению");click("quick-files");
 assert(!elem("panel-files").hidden&&elem("panel-home").hidden&&elem("nav-files").attrs["aria-current"]==="page");
 await click("monitorrefresh");await click("previewstart");assert.equal(calls.length,0);
 click("nav-appearance");assert(!elem("panel-appearance").hidden);assert.equal(calls.length,0);
 await state([]);assert(elem("panel-appearance").hidden&&!elem("panel-home").hidden&&elem("previewdetails").hidden);
 assert(elem("quick-appearance").hidden&&elem("grant-files").textContent==="Недоступно");click("quick-connection");assert(!elem("panel-connection").hidden&&elem("panel-home").hidden);
 events.pagehide();assert.equal(run("session"),"");assert(elem("active").hidden);assert.equal(elem("devname").textContent,"");
 assert.equal(elem("uptime").textContent,"");assert.equal(elem("checked").textContent,"");assert(elem("nav-connection").disabled);
 assert.equal(calls.length,0);console.log("PASS actual production mobile navigation: disconnected, disabled scope, navigation-only, revoked, pagehide. No real network or host.");
})().catch(err=>{console.error(err);process.exitCode=1});
