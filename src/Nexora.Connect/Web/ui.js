"use strict";
const $=id=>document.getElementById(id);
let ticket="",session="",epoch=0,timer=0;
function view(id,msg=""){const changed=$(id).hidden;for(const k of ["join","wait","active"])$(k).hidden=k!==id;$("info").textContent=msg;if(changed){const target=$(id).querySelector("input,button");if(target)target.focus({preventScroll:true});}}
function reset(msg){epoch++;clearTimeout(timer);ticket="";session="";$("code").value="";$("pairid").textContent="";$("devname").textContent="";view("join",msg);}
async function req(path,body,proof){
 const headers={"Content-Type":"application/json"};if(proof)headers["X-Nexora-Proof"]=proof;
 const r=await fetch("/v1/"+path,{method:"POST",headers,body:JSON.stringify(body),cache:"no-store",credentials:"omit",redirect:"error",signal:AbortSignal.timeout(6000)});
 if(!r.ok)throw Error(r.status===429?"Слишком много запросов. Подожди немного.":r.status===403?"Нет доступа: код неверен, истёк или доступ отозван.":"Запрос не выполнен.");
 return r.status===204?null:r.json();
}
async function status(e){
 try{const x=await req("status",{},session);if(e!==epoch)return;
 $("devname").textContent=x.device;$("uptime").textContent=x.uptimeSeconds+" с";$("checked").textContent=new Date().toLocaleTimeString("ru",{hour:"2-digit",minute:"2-digit",second:"2-digit"});view("active");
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
$("leave").onclick=async()=>{const e=epoch,p=session;try{await req("disconnect",{},p);if(e===epoch)reset("Сессия завершена.");}catch(err){if(e===epoch)reset(err.message);}};
window.addEventListener("pagehide",()=>{epoch++;clearTimeout(timer);ticket="";session="";});
window.addEventListener("pageshow",e=>{if(e.persisted)reset("Для новой сессии запроси код на ПК.");});
