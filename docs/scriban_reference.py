"""Reference (oracle) implementation of the Unity Scriban template generator, in Python.

Reproduces ScribanDataManager.GenerateScribanTemplateFromJson of the Unity config editor for the body of the
template (the JSON part). On NS_Basic.json it gives exactly the body of NS_Basic.json.scriban (672,309 characters).
Not part of the editor: it is the executable specification for the C# port (design document, section 8A.4).
Header (_Countries block and include file text) is not done here, see section 8A.4 steps 5 and 6.

Usage: python3 -I scriban_reference.py NS_Basic.json NS_Basic.json.scriban
"""
import json,re,sys
class N(str): pass            # raw number text
def load(t):
    return json.loads(t,parse_float=N,parse_int=N)
def comp(v):
    return ser(v,None,0)
def ser(v,ind,lvl):
    if isinstance(v,N): return str(v)
    if isinstance(v,dict):
        if not v: return '{}'
        if ind is None: return '{'+','.join(json.dumps(k,ensure_ascii=False)+':'+ser(x,ind,lvl) for k,x in v.items())+'}'
        pad=' '*(ind*(lvl+1)); end=' '*(ind*lvl)
        return '{\n'+',\n'.join(pad+json.dumps(k,ensure_ascii=False)+': '+ser(x,ind,lvl+1) for k,x in v.items())+'\n'+end+'}'
    if isinstance(v,list):
        if not v: return '[]'
        if ind is None: return '['+','.join(ser(x,ind,lvl) for x in v)+']'
        pad=' '*(ind*(lvl+1)); end=' '*(ind*lvl)
        return '[\n'+',\n'.join(pad+ser(x,ind,lvl+1) for x in v)+'\n'+end+']'
    return json.dumps(v,ensure_ascii=False)
def indented(v): return ser(v,2,0)
def collect(obj,path,rep):
    base=path+('.' if path else '')
    for k,v in obj.items():
        if k=='//scriban_for_loops' and isinstance(v,dict):
            for lk,lv in v.items():
                if lk not in obj or not isinstance(lv,dict): continue
                a=lv.get('//scriban_for_loop_array_name'); e=lv.get('//scriban_for_loop_element_name')
                if not isinstance(a,str) or not isinstance(e,str): continue
                items=obj[lk]
                if not isinstance(items,list) or not items: continue
                it=items[0]
                rep[base+lk]=[comp(it),'\n{{- for %s in %s }}\n'%(e,a)+indented(it)+'\n{{ if !for.last }},{{ end }}{{- end }}\n']
        if isinstance(v,list):
            for i,it in enumerate(v):
                if not isinstance(it,dict): continue
                if '//scriban_for_loop_array_name' not in it or '//scriban_for_loop_element_name' not in it:
                    collect(it,base+k+'.'+str(i),rep); continue
                a=it['//scriban_for_loop_array_name']; e=it['//scriban_for_loop_element_name']
                if not isinstance(a,str) or not isinstance(e,str): continue
                rep[base+k+'.'+str(i)]=[comp(it),'\n{{- for %s in %s }}\n'%(e,a)+indented(it)+'\n{{ if !for.last }},{{ end }}{{- end }}\n']
        elif isinstance(v,dict):
            collect(v,base+k,rep)
def strip(s):
    s=re.sub(r',\s*"//scriban_for_loop_array_name":\s*".*?"(?:,\s*"//scriban_for_loop_element_name":\s*".*?")?','',s)
    # balanced-brace removal of //scriban_for_loops
    out='';i=0;key=re.compile(r',\s*"//scriban_for_loops":\s*\{')
    while True:
        m=key.search(s,i)
        if not m: out+=s[i:];break
        out+=s[i:m.start()]; d=1;j=m.end()
        while d: 
            c=s[j]
            if c=='{':d+=1
            elif c=='}':d-=1
            j+=1
        i=j
    return re.sub(r',\s*"//scriban_include_file":\s*"[^"]*"','',out)
def gen(text):
    doc=load(text); data=comp(doc)
    rep={}; collect(doc,'',rep)
    # tree: nodes by path; leaves first
    paths=sorted(rep,key=lambda p:-p.count('.'))
    for p in paths:
        s,r=rep[p]; data=data.replace(s,r)
        parts=p.split('.')
        for n in range(len(parts)-1,0,-1):
            q='.'.join(parts[:n])
            if q in rep:
                rep[q][0]=rep[q][0].replace(s,r); rep[q][1]=rep[q][1].replace(s,r);break
    return strip(data),doc
if __name__=='__main__':
    t=open(sys.argv[1],encoding='utf-8-sig').read()
    out,doc=gen(t)
    g=open(sys.argv[2],encoding='utf-8').read()
    i=g.index('{"metadata"'); head=g[:i]; body=g[i:]
    print('golden body len',len(body),'mine',len(out),'equal',body==out)
    if body!=out:
        for k,(a,b) in enumerate(zip(body,out)):
            if a!=b: print(k,repr(body[k-120:k+120]));print(repr(out[k-120:k+120]));break
    print(repr(head[:90]),len(head))
