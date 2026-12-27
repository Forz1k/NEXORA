"use strict";
const $=id=>document.getElementById(id);
let ticket="",session="",epoch=0,timer=0;
let monitorEpoch=0,monitorDisplayTimer=0;
function clearMonitor(){
 monitorEpoch++;clearTimeout(monitorDisplayTimer);$("monitorlab").hidden=true;$("monitorcpu").textContent="—";$("monitorram").textContent="—";
 $("monitorstatus").textContent="Нет измерения";$("monitorrefresh").disabled=false;
}
function showMonitor(capabilities){
 clearMonitor();
 const normal=capabilities.includes("connect.coarse-monitor");
 const synthetic=capabilities.includes("connect.synthetic-coarse-monitor")||capabilities.includes("connect.synthetic-shared-coarse-monitor");
 $("monitorkind").textContent=normal?"ЛОКАЛЬНЫЙ МОНИТОРИНГ":"ЛАБОРАТОРИЯ / МОНИТОР";
 $("monitorlab").hidden=!(normal||synthetic);
}
$("monitorrefresh").onclick=async()=>{
 if(!session||$("monitorlab").hidden||mobilePage!=="home")return;
 const e=++monitorEpoch,proof=session;clearTimeout(monitorDisplayTimer);
 $("monitorcpu").textContent="—";$("monitorram").textContent="—";
 $("monitorstatus").textContent="Измерение…";$("monitorrefresh").disabled=true;
 try{
  const x=await req("monitor",{},proof);if(e!==monitorEpoch)return;
  const valid=n=>n===null||Number.isInteger(n)&&n>=0&&n<=100&&n%5===0;
  if(!x||!["available","unavailable"].includes(x.status)||!valid(x.cpuPercent)||!valid(x.ramUsedPercent))throw Error("Некорректное измерение.");
  if(x.status==="available"){
   $("monitorcpu").textContent=x.cpuPercent===null?"—":x.cpuPercent+" %";
   $("monitorram").textContent=x.ramUsedPercent===null?"—":x.ramUsedPercent+" %";
   $("monitorstatus").textContent="Разовое измерение. Нет автоматического обновления.";
   // Local-only presentation expiry; never refresh a sample or contact Host.
   monitorDisplayTimer=setTimeout(()=>{if(e===monitorEpoch){
     $("monitorcpu").textContent="—";$("monitorram").textContent="—";$("monitorstatus").textContent="Измерение устарело. Запроси новое.";
   }},10000);
  }else $("monitorstatus").textContent="Измерение недоступно. Запроси позднее.";
 }catch(err){if(e===monitorEpoch){clearMonitor();$("info").textContent=err.message;}}
 finally{if(e===monitorEpoch)$("monitorrefresh").disabled=false;}
};
let previewId="",previewEpoch=0;
function clearPreview(){
 previewEpoch++;previewId="";$("previewlab").hidden=true;$("previewdetails").hidden=true;
 $("previewid").textContent="";$("previewstatus").textContent="";$("previewstart").disabled=false;
 $("previewrefresh").disabled=false;$("previewcancel").disabled=false;
}
function showPreview(available){if(!available)clearPreview();else $("previewlab").hidden=false;}
function previewReceipt(x){
 const phases={pending:"Сверь номер запроса на ПК. Ожидается отдельное разрешение владельца.",
 opening:"Владелец подтвердил запрос. Ожидается открытие окна.",
 shown:"На ПК показан встроенный предпросмотр. Настройки не изменены.",
 closed:"Окно предпросмотра закрыто. Настройки не изменены.",
 cancelled:"Запрос отменён.",denied:"Владелец отказал.",expired:"Время запроса истекло.",
 unavailable:"Предпросмотр недоступен. Настройки не изменены."};
 if(!x||x.kind!=="night"||x.id!==previewId||typeof x.phase!=="string"||!Object.hasOwn(phases,x.phase))throw Error("Некорректное подтверждение.");
 $("previewdetails").hidden=false;$("previewstatus").textContent=phases[x.phase];
 $("previewcancel").disabled=!["pending","opening","shown"].includes(x.phase);
}
$("previewstart").onclick=async()=>{
 if(!session||$("previewlab").hidden||mobilePage!=="appearance"||previewId)return;
 const e=++previewEpoch,proof=session;$("previewstart").disabled=true;
 $("previewdetails").hidden=false;$("previewstatus").textContent="Запрос…";
 try{
  const x=await req("preview/request",{kind:"night"},proof);if(e!==previewEpoch)return;
  if(!x||x.phase!=="pending"||typeof x.id!=="string"||!(/^[A-F0-9]{32}$/).test(x.id))throw Error("Запрос не подтверждён.");
  previewId=x.id;$("previewid").textContent=previewId;previewReceipt(x);
 }catch(err){if(e===previewEpoch){$("previewstatus").textContent=err.message+" Проверь разрешение на ПК."; $("previewcancel").disabled=true; $("previewrefresh").disabled=true;}}
};
$("previewrefresh").onclick=async()=>{
 if(!session||!previewId)return;
 const e=previewEpoch,proof=session,id=previewId;$("previewrefresh").disabled=true;
 try{const x=await req("preview/status",{id},proof);if(e===previewEpoch)previewReceipt(x);}
 catch(err){if(e===previewEpoch)$("previewstatus").textContent=err.message;}
 finally{if(e===previewEpoch)$("previewrefresh").disabled=false;}
};
$("previewcancel").onclick=async()=>{
 if(!session||!previewId)return;
 const e=previewEpoch,proof=session,id=previewId;$("previewcancel").disabled=true;
 try{await req("preview/cancel",{id},proof);if(e===previewEpoch)$("previewstatus").textContent="Запрос отменён.";}
 catch(err){if(e===previewEpoch){$("previewstatus").textContent="Отмена не подтверждена. Проверь состояние запроса."; $("previewcancel").disabled=false;}}
};
let transferId="",transferTimer=0,transferEpoch=0,transferDigest="",publicationMode=false;
const fixtureName="nexora-connect-fixture.txt";
function clearTransfer(){
 transferEpoch++;clearTimeout(transferTimer);transferId="";transferDigest="";$("transferrefresh").hidden=true;$("transferrefresh").disabled=false;$("transferdetails").hidden=true;$("transferempty").hidden=false;$("transferstart").disabled=false;
 $("transferprogress").value=0;$("transferid").textContent="";$("transferstatus").textContent="";$("transfercount").textContent="";
}
function transferMessage(msg){$("transferdetails").hidden=false;$("transferempty").hidden=true;$("transferstatus").textContent=msg;}

let mobilePage="home";
const mobileTitles={home:"Мой компьютер",files:"Файлы",appearance:"Оформление",connection:"Сессия"};
// These are local presentation routes only. Navigation must never request a grant,
// trigger monitoring, start a transfer, apply appearance, or probe a device.
function renderMobilePage(requested,focus=false){
 const active=Boolean(session)&&!$("active").hidden;
 const allowed={home:active,files:active&&!$("transferlab").hidden,
    appearance:active&&!$("previewlab").hidden,connection:active};
 mobilePage=allowed[requested]?requested:"home";
 for(const key of Object.keys(mobileTitles)){
  $("panel-"+key).hidden=!active||key!==mobilePage;
  const control=$("nav-"+key);control.disabled=!allowed[key];
  if(key!=="home"){const quick=$("quick-"+key);quick.hidden=!allowed[key];quick.disabled=!allowed[key];}
  if(active&&key===mobilePage)control.setAttribute("aria-current","page");else control.removeAttribute("aria-current");
 }
 $("page-title").textContent=mobileTitles[mobilePage];
 if(focus&&active)$("page-title").focus();
}
for(const key of Object.keys(mobileTitles)){
 $("nav-"+key).onclick=()=>renderMobilePage(key,true);
 if(key!=="home")$("quick-"+key).onclick=()=>renderMobilePage(key,true);
}
function view(id,msg=""){const changed=$(id).hidden;for(const k of ["join","wait","active"])$(k).hidden=k!==id;renderMobilePage(id==="active"?mobilePage:"home");$("info").textContent=msg;if(changed){const target=$(id).querySelector("input,button");if(target)target.focus({preventScroll:true});}}
function reset(msg){clearMonitor();clearTransfer();clearPreview();publicationMode=false;$("transferlab").hidden=true;epoch++;clearTimeout(timer);ticket="";session="";$("code").value="";$("pairid").textContent="";$("devname").textContent="";$("uptime").textContent="";$("checked").textContent="";view("join",msg);}
async function req(path,body,proof){
 const headers={"Content-Type":"application/json"};if(proof)headers["X-Nexora-Proof"]=proof;
 const r=await fetch("/v1/"+path,{method:"POST",headers,body:JSON.stringify(body),cache:"no-store",credentials:"omit",redirect:"error",signal:AbortSignal.timeout(6000)});
 if(!r.ok)throw Error(r.status===429?"Слишком много запросов. Подожди немного.":r.status===403?"Нет доступа: код неверен, истёк или доступ отозван.":"Запрос не выполнен.");
 return r.status===204?null:r.json();
}
async function status(e){
 clearMonitor();
 try{const x=await req("status",{},session);if(e!==epoch)return;
 $("devname").textContent=x.device;$("uptime").textContent=x.uptimeSeconds+" с";$("checked").textContent=new Date().toLocaleTimeString("ru",{hour:"2-digit",minute:"2-digit",second:"2-digit"});view("active");const transferAllowed=x.capabilities.includes("connect.synthetic-transfer");
 if(!transferAllowed)clearTransfer();$("transferlab").hidden=!transferAllowed;publicationMode=x.capabilities.includes("connect.synthetic-publication");
 showMonitor(x.capabilities);
 const previewAllowed=x.capabilities.includes("connect.synthetic-night-preview");showPreview(previewAllowed);renderMobilePage(mobilePage);
 // These labels describe capabilities in the latest typed response, not an actual or permanent owner grant.
 $("grant-monitor").textContent=$("monitorlab").hidden?"Недоступно":"По разрешению";
 $("grant-files").textContent=transferAllowed?"По разрешению":"Недоступно";
 $("grant-appearance").textContent=previewAllowed?"По разрешению":"Недоступно";
 $("capdescription").textContent=x.capabilities.includes("connect.coarse-monitor")?"Разрешены статус и отдельные измерения CPU/RAM. Управления системой нет.":previewAllowed?"Запрос встроенного локального предпросмотра разрешён; владелец подтверждает его отдельно. Управления системой нет.":$("transferlab").hidden?"Разрешён только просмотр состояния этой сессии. Права на управление системой не выдавались.":"Просмотр состояния; тестовые байты — после отдельного разрешения. Управления системой нет.";
 }catch(err){if(e===epoch)reset(err.message);}
}
async function poll(e){
 try{const x=await req("claim",{},ticket);if(e!==epoch)return;
 if(x.status==="waiting"){timer=setTimeout(()=>poll(e),1500);return;}
 if(x.status!=="connected"||!x.session)throw Error("Сессия не создана.");
 ticket="";session=x.session;await status(e);
 }catch(err){if(e===epoch)reset(err.message);}
}
$("pairform").addEventListener("submit",async ev=>{
 ev.preventDefault();const e=++epoch,btn=ev.submitter;if(btn)btn.disabled=true;
 try{const x=await req("pair",{code:$("code").value,label:$("label").value.trim()});if(e!==epoch)return;
 $("code").value="";ticket=x.ticket;$("pairid").textContent=x.id;view("wait");$("cancel").focus();await poll(e);
 }catch(err){if(e===epoch)reset(err.message);}finally{if(btn)btn.disabled=false;}
});
$("cancel").onclick=async()=>{const p=ticket;reset("Отменяем заявку…");const e=epoch;if(p)try{await req("cancel",{},p);if(e===epoch)reset("Заявка отменена.");}catch{if(e===epoch)reset("Подтверждения отмены нет. Отзови заявку на ПК или дождись истечения срока.");}};
$("refresh").onclick=()=>status(epoch);
$("leave").onclick=async()=>{
 const p=session;reset("Завершаем сессию…");const e=epoch;
 if(!p)return;
 try{await req("disconnect",{},p);if(e===epoch)reset("Сессия завершена.");}
 catch{if(e===epoch)reset("Подтверждения отключения нет. Отзови устройство на ПК или дождись истечения срока.");}
};
window.addEventListener("pagehide",()=>reset(""));
window.addEventListener("pageshow",e=>{if(e.persisted)reset("Для новой сессии запроси код на ПК.");});

async function sendFixture(e,proof,fixture,offset){
 while(e===transferEpoch && offset<fixture.length){
  const piece=fixture.slice(offset,offset+512);
  const r=await fetch("/v1/transfer/chunk",{method:"POST",headers:{"Content-Type":"application/octet-stream","X-Nexora-Proof":proof,"X-Nexora-Transfer":transferId,"X-Nexora-Offset":String(offset)},body:piece,cache:"no-store",credentials:"omit",redirect:"error",signal:AbortSignal.timeout(6000)});
  if(!r.ok)throw Error("Передача остановлена.");
  const x=await r.json();if(e!==transferEpoch)return;
  if(x.id!==transferId||x.received!==offset+piece.length||x.published!==false||x.storage!=="memory-only")throw Error("Некорректное подтверждение.");
  offset=x.received;$("transferprogress").value=offset;$("transfercount").textContent=offset+" / "+fixture.length+" байт";transferMessage("Проверено "+offset+" / "+fixture.length+" байт");
  if(offset===fixture.length){
   if(x.phase!=="verified"||x.verifiedSha256!==await fixtureHash(fixture))throw Error("Дайджест не совпал.");
   if(e!==transferEpoch)return;
   if(publicationMode){
    transferMessage("SHA-256 совпал. Файл ещё не сохранён: отдельное решение владельца в консоли.");
    $("transferrefresh").hidden=false;
   }else transferMessage("SHA-256 совпал. Файл не сохранён.");
   $("transfercancel").textContent="Закрыть отчёт";return;
  }
 }
}
async function fixtureHash(bytes){return Array.from(new Uint8Array(await crypto.subtle.digest("SHA-256",bytes)),b=>b.toString(16).padStart(2,"0")).join("").toUpperCase();}
async function watchTransfer(e,proof,fixture){
 try{
  const x=await req("transfer/status",{id:transferId},proof);if(e!==transferEpoch)return;
  if(x.id!==transferId||x.published!==false)throw Error("Некорректное подтверждение.");
  if(x.phase==="pending"){transferTimer=setTimeout(()=>watchTransfer(e,proof,fixture),1000);return;}
  if(x.phase!=="approved"||x.received!==0)throw Error("Передача недоступна.");
  await sendFixture(e,proof,fixture,0);
 }catch(err){
  if(e===transferEpoch){transferMessage(err.message+" Отмени отчёт или дождись истечения срока.");$("transfercancel").textContent="Отменить передачу";}
 }
}
$("transferstart").onclick=async()=>{
 if(!session||$("transferlab").hidden||mobilePage!=="files"||!window.isSecureContext)return;
 clearTransfer();const e=++transferEpoch,proof=session;
 $("transferstart").disabled=true;$("transfercancel").hidden=false;$("transfercancel").textContent="Отменить передачу";
 try{
  const bytes=new TextEncoder().encode("NEXORA CONNECT SYNTHETIC TRANSFER FIXTURE v1.\n".repeat(96));
  const digest=await fixtureHash(bytes);
  if(e!==transferEpoch)return;
  transferDigest=digest;
  const x=await req("transfer/request",{name:fixtureName,size:String(bytes.length),sha256:digest,contentType:"text/plain"},proof);
  if(e!==transferEpoch)return;
  if(x.phase!=="pending"||x.published!==false)throw Error("Заявка не создана.");
  transferId=x.id;$("transferid").textContent=x.id;$("transferprogress").max=bytes.length;$("transfercount").textContent="0 / "+bytes.length+" байт";
  transferMessage("Сверь ID в консоли ПК. Разрешение: transfer-approve ID.");
  await watchTransfer(e,proof,bytes);
 }catch(err){if(e===transferEpoch){transferMessage(err.message);if(!transferId){$("transferstart").disabled=false;$("transfercancel").hidden=true;}}}
};
// Read-only receipt refresh after the separate local owner approval. The
// browser cannot publish, choose a destination or retry a disk operation.
$("transferrefresh").onclick=async()=>{
 if(!publicationMode||!session||!transferId)return;
 const e=transferEpoch,proof=session,id=transferId;$("transferrefresh").disabled=true;
 try{
  const x=await req("transfer/status",{id},proof);if(e!==transferEpoch)return;
  if(x.id!==id||x.verifiedSha256!==transferDigest||x.received!==x.size)throw Error("Некорректное подтверждение.");
  if(x.phase==="published"&&x.published===true&&x.storage==="owner-file"){
   transferMessage("Проверенный тестовый файл сохранён владельцем. Существующий файл не заменялся.");
   $("transferrefresh").hidden=true;
  }else if(x.phase==="verified"&&x.published===false){
   transferMessage("Файл ещё не сохранён: ожидается отдельное решение владельца.");
  }else if(["publish-failed","publish-unconfirmed"].includes(x.phase)&&x.published===false){
   transferMessage("Публикация не подтверждена. Владелец должен проверить тестовую папку; повторов нет.");
   $("transferrefresh").hidden=true;
  }else throw Error("Некорректное подтверждение.");
 }catch(err){if(e===transferEpoch)transferMessage(err.message);}
 finally{if(e===transferEpoch)$("transferrefresh").disabled=false;}
};
$("transfercancel").onclick=async()=>{
 const id=transferId,proof=session;clearTransfer();$("transfercancel").hidden=false;const e=transferEpoch;
 if(id&&proof)try{await req("transfer/cancel",{id},proof);}catch{if(e===transferEpoch)transferMessage("Нет подтверждения отмены; проверь консоль. Действие истечёт автоматически.");}
};
