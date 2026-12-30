//! Explicit default-No owner consent. No session, preference or name is saved.
use super::{Data,Raw,Page,KillTimer,SetTimer,wide,privacy,session_notice};
use std::{cell::{Cell,RefCell},ptr::null_mut};
#[link(name="user32")]unsafe extern "system"{fn MessageBoxW(w:Raw,text:*const u16,title:*const u16,flags:u32)->i32;}
#[derive(Default)]
pub(super) struct State{client:RefCell<Option<privacy::Client>>,last:RefCell<privacy::View>,registered:Cell<bool>,epoch:Cell<u64>,failed:Cell<bool>}
impl State{
 pub fn enabled(&self)->bool{self.client.borrow().is_some()}
 pub fn view(&self)->privacy::View{
  self.client.borrow().as_ref().map_or_else(||if self.failed.get(){privacy::View::Unavailable}else{privacy::View::Off},privacy::Client::read)
 }
 pub fn stop(&self,w:Raw){
  self.epoch.set(self.epoch.get().wrapping_add(1));
  self.client.borrow_mut().take();self.last.replace(privacy::View::Off);self.failed.set(false);
  if self.registered.replace(false){unsafe{KillTimer(w,privacy::TICK)};session_notice::release(w);}
 }
 pub fn toggle(&self,d:&Data,w:Raw){
  if self.enabled(){self.stop(w);d.paint_layout(true);d.redraw();return}
  if self.registered.get()||d.reference_scene()||!d.focus_pointer_available(w)||d.page.get()!=Page::Privacy||!d.pinned.get(){return}
  self.failed.set(false);if !session_notice::acquire(w){self.failed.set(true);d.redraw();return}
  let epoch=self.epoch.get();self.registered.set(true);
  let yes=unsafe{MessageBoxW(w,wide("До 10 минут показывать имена процессов с наблюдаемыми активными сессиями микрофона? Звук не записывается и никуда не передаётся. Отключение, блокировка, сон или скрытие острова прекращают доступ.").as_ptr(),wide("NEXORA · Метаданные микрофона").as_ptr(),0x4|0x100|0x20)}==6;
  if self.epoch.get()!=epoch{return}
  if !yes||!d.focus_pointer_available(w)||!d.pinned.get()||d.page.get()!=Page::Privacy{self.stop(w);d.redraw();return}
  let c=privacy::Client::open();
  if c.is_none()||unsafe{SetTimer(w,privacy::TICK,400,null_mut())}==0{drop(c);self.stop(w);self.failed.set(true);}
  else{self.client.replace(c);}
  d.prepared.borrow_mut().take();d.invalidate_border_cache();
  d.paint_layout(true);d.redraw();
 }
 pub fn tick(&self,d:&Data,w:Raw){
  if !self.enabled(){return}
  if !d.focus_pointer_available(w)||self.client.borrow().as_ref().is_some_and(|c|c.expired()){self.stop(w);d.paint_layout(true);d.redraw();return}
  let v=self.view();if *self.last.borrow()!=v{self.last.replace(v);d.paint_layout(true);d.redraw();}
 }
}
