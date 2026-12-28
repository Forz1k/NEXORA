// Actual production ui.js, deterministic synthetic DOM and deferred fetches.
// No browser, real device, listener or credentials; only asynchronous UI state.
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const vm=require('node:vm');
const elements=new Map(),requests=[];
function element(id){
 if(!elements.has(id))elements.set(id,{hidden:true,textContent:'',value:'',disabled:false,setAttribute(){},removeAttribute(){},focus(){},querySelector(){return null;},addEventListener(){}});
 return elements.get(id);
}
const context=vm.createContext({document:{getElementById:element},window:{addEventListener(){}},
 fetch:(url,init)=>new Promise(resolve=>requests.push({url,init,resolve})),
 setTimeout:()=>1,clearTimeout(){},AbortSignal:{timeout(){return undefined;}},Date});
vm.runInContext(fs.readFileSync(path.join(__dirname,'../../src/Nexora.Connect/Web/ui.js'),'utf8'),context);
const evalUi=code=>vm.runInContext(code,context);
const respond=(url,body,code=200)=>{
 const i=requests.findIndex(r=>r.url==='/v1/'+url);assert(i>=0,url);
 const req=requests.splice(i,1)[0];req.resolve({ok:code>=200&&code<300,status:code,json:async()=>body});return req;
};
const connected=()=>evalUi('session="synthetic-test-proof";view("active");showMonitor(["connect.coarse-monitor"]);');
function hidden(){assert(element('monitorlab').hidden);assert.equal(element('monitorcpu').textContent,'—');assert.equal(element('monitorram').textContent,'—');assert(element('active').hidden);}
(async()=>{
 connected();let first=evalUi('$("monitorrefresh").onclick()');respond('monitor',{status:'available',cpuPercent:20,ramUsedPercent:40});await first;
 assert.equal(element('monitorcpu').textContent,'20 %');assert.equal(element('monitorram').textContent,'40 %');
 let late=evalUi('$("monitorrefresh").onclick()');let leave=evalUi('$("leave").onclick()');hidden();assert.equal(evalUi('session'),'');
 respond('monitor',{status:'available',cpuPercent:80,ramUsedPercent:90});await late;hidden();
 const disconnect=respond('disconnect',null,204);assert.equal(disconnect.init.headers['X-Nexora-Proof'],'synthetic-test-proof');await leave;hidden();
 assert.equal(element('info').textContent,'Сессия завершена.');
 console.log('PASS production UI leave clears immediately and rejects late monitor response');
 connected();let lateStatus=evalUi('status(epoch)');leave=evalUi('$("leave").onclick()');hidden();
 respond('status',{device:'synthetic',uptimeSeconds:3,capabilities:['connect.coarse-monitor']});await lateStatus;hidden();
 respond('disconnect',null,403);await leave;hidden();assert.match(element('info').textContent,/Подтверждения отключения нет/);
 assert.equal(requests.length,0);console.log('PASS production UI leave rejects late status and reports unconfirmed disconnect');
})().catch(err=>{console.error(err);process.exitCode=1;});
