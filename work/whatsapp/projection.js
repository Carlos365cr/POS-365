async function projectWhatsappSnapshot(stream){
 const stack=[];let root,done=false,mode='',raw='',keep=false,unicode=0,escaped=false;
 const fail=()=>{throw Error('No se pudo leer el catálogo del artículo.');};
 function slot(){
  const parent=stack.at(-1);if(!parent){if(done)fail();return {keep:true,role:'snapshot'};}
  if(parent.type==='object'&&parent.state!=='value'||parent.type==='array'&&!['first','value'].includes(parent.state))fail();
  let retain=parent.keep;
  if(parent.role==='snapshot')retain=retain&&['contactsState','companyHeader','purchases','cashOutEntries','cxpState'].includes(parent.key);
  if(parent.type==='object'&&['xmlDocument','originalXml','xml','history','photo'].includes(parent.key))retain=false;
  return {keep:retain,role:'field'};
 }
 function finish(value,info){
  const parent=stack.at(-1);if(!parent){root=value;done=true;return;}
  if(parent.type==='object'){if(info.keep)parent.value[parent.key]=value;parent.state='comma';}
  else{if(info.keep){parent.value.push(value);}parent.state='comma';}
 }
 function token(type,text){
  const top=stack.at(-1);
  if(type==='string'&&top?.type==='object'&&['first','key'].includes(top.state)){
   top.key=JSON.parse(text);top.state='colon';return;
  }
  if(type===':'){if(top?.type!=='object'||top.state!=='colon')fail();top.state='value';return;}
  if(type===','){if(!top||top.state!=='comma')fail();top.state=top.type==='object'?'key':'value';return;}
  if(type==='}'||type===']'){
   if(!top||top.type!==(type==='}'?'object':'array')||!['first','comma'].includes(top.state))fail();
   stack.pop();finish(top.value,top);return;
  }
  const info=slot();
  if(type==='{'||type==='['){
   if(info.keep&&(info.role==='snapshot'||info.role==='article'||info.role==='details')&&type!=='{')fail();
   if(info.keep&&info.role==='articles'&&type!=='[')fail();
   if(stack.length>=128)fail();
   stack.push({...info,type:type==='{'?'object':'array',state:'first',value:info.keep?(type==='{'?Object.create(null):[]):undefined});return;
  }
  if(info.keep&&['snapshot','articles','article','details'].includes(info.role)&&!(type==='literal'&&text==='null'&&['articles','details'].includes(info.role)))fail();
  finish(info.keep?JSON.parse(text):undefined,info);
 }
 const reader=stream.pipeThrough(new TextDecoderStream('utf-8',{fatal:true})).getReader();
 try{
  while(true){
   const next=await reader.read();if(next.done)break;
   const text=next.value;let i=0;
   while(i<text.length){
    if(mode==='string'){
     if(unicode){const c=text[i++];if(!/[0-9a-f]/i.test(c))fail();if(keep)raw+=c;unicode--;continue;}
     if(escaped){const c=text[i++];if(!'"\\/bfnrtu'.includes(c))fail();if(keep)raw+=c;escaped=false;if(c==='u')unicode=4;continue;}
     const special=/["\\\u0000-\u001f]/g;special.lastIndex=i;const match=special.exec(text),end=match?match.index:text.length;
     if(keep){raw+=text.slice(i,end);if(raw.length>8*1024*1024)fail();}i=end;if(!match)continue;
     const c=text[i++];if(keep)raw+=c;
     if(c==='\\'){escaped=true;continue;}
     if(c!=='"')fail();token('string',raw);mode='';raw='';continue;
    }
    if(mode==='literal'){
     const delimiter=/[\s{}\[\],:"]/g;delimiter.lastIndex=i;const match=delimiter.exec(text),end=match?match.index:text.length;
     raw+=text.slice(i,end);i=end;if(raw.length>1024)fail();if(!match)continue;
     if(!/^(?:true|false|null|-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?)$/.test(raw))fail();token('literal',raw);raw='';mode='';continue;
    }
    const c=text[i++];if(/[ \r\n\t]/.test(c))continue;
    if(c==='"'){
     const top=stack.at(-1);keep=top?.type==='object'&&['first','key'].includes(top.state)?true:slot().keep;
     mode='string';raw=keep?'"':'';continue;
    }
    if('{}[],:'.includes(c)){token(c);continue;}
    if(!/[tfn\d-]/.test(c))fail();mode='literal';raw=c;
   }
  }
  if(mode==='literal'){if(!/^(?:true|false|null|-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?)$/.test(raw))fail();token('literal',raw);mode='';}
  if(mode||stack.length||!done)fail();return root;
 }finally{await reader.cancel().catch(()=>{});reader.releaseLock();}
}
