import {build} from 'esbuild';
import {readFile, writeFile, readdir} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import path from 'node:path';
const result=await build({entryPoints:['editor.js'],bundle:true,write:false,minify:true,format:'iife',target:'chrome100',metafile:true,legalComments:'inline'});
const script=result.outputFiles[0].text.replaceAll('</script','<\\/script');
const css=await readFile('editor.css','utf8');
const hash=s=>createHash('sha256').update(s).digest('base64');
const packages=new Set();
for(const file of Object.keys(result.metafile.inputs)){const parts=file.split(/[\\/]/), i=parts.lastIndexOf('node_modules');if(i>=0)packages.add(parts[i+1].startsWith('@')?path.join('node_modules',parts[i+1],parts[i+2]):path.join('node_modules',parts[i+1]));}
let notices='';
for(const dir of [...packages].sort()){const files=await readdir(dir);const license=files.find(f=>/^licen[sc]e(?:\.|$)/i.test(f));if(!license)throw new Error(`Missing license in ${dir}`);notices+=`\n${dir}\n${await readFile(path.join(dir,license),'utf8')}\n`;}
notices=notices.replaceAll('--','- -');
const html=`<!doctype html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'sha256-${hash(script)}'; style-src 'unsafe-inline'; img-src 'none'; connect-src 'none'; base-uri 'none'; form-action 'none'"><style>${css}</style></head><body><div id="editor"></div><script>${script}</script><!-- Third-party license notices:${notices} --></body></html>`;
await writeFile('editor.html',html);
