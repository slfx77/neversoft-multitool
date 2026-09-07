"""Independent Pillow reference for the defined GameMIDlet authored-spawn view.

Reads previously exported scene.json/images and adjacent original BOX/SEQ
resources, without executing game code. --verify compares actual --render
artifacts; optional --output writes research PNGs/traces. Source branch
evidence and snapshot assumptions are in docs/formats/mobile-jamdat.md.
"""
import argparse,json,struct,hashlib
from pathlib import Path
from PIL import Image

COLORS=[2105568,4210752,7314902,5590856,0,10924730,15857403]
def s16(v):return (v+32768)%65536-32768
def div(a,b):return abs(a)//abs(b)*(1 if a*b>=0 else -1)

def render(root,level,width=128,height=160):
 d=root/f'level_{level:02d}'; manifest=json.loads((d/'scene.json').read_text());scene=manifest['scene']
 defs=scene['definitions'];ins=scene['instances'];bgs=scene['backgroundDefinitions'];segs=scene['segments'];layers=scene['layers']
 images={int(k):Image.open(d/v).convert('RGBA') for k,v in manifest['imageFiles'].items()}
 player=[i for i in ins if defs[i['definitionIndex']]['flags']&1 and i['stateBits']&15==0][-1]
 source=Path(manifest['source']).parent;seqbytes=(source/'s.seq').read_bytes();count=struct.unpack_from('<h',seqbytes)[0]
 assert count>0 and len(seqbytes)==2+count*2
 seq=struct.unpack('<'+'h'*count,seqbytes[2:]);frame=seq[seq[3+(29 if level in (3,4) else 0)]]
 box=struct.unpack_from('<6b2h',(source/'s.box').read_bytes(),1+10*frame);base=struct.unpack_from('<h',(source/'s.box').read_bytes(),1+10*(frame//16*16)+6)[0]
 sprite=dict(width=box[1],height=box[0],ox=(14-box[4]+128)%256-128,oy=(21-box[5]+128)%256-128,sx=s16(box[6]-base),sy=box[7],image=defs[player['definitionIndex']]['imageIndex']+(frame>>4))
 cam=max(0,s16(player['x']-width//2));bottom=height-40;shift=max(0,player['elevation']+player['depth']-(height-80)//2)
 fill=COLORS[level]; canvas=Image.new('RGBA',(width,height),(fill>>16,fill>>8&255,fill&255,255));calls=[];current_layer=0;player_drawn=False
 candidates=scene['adjacency'];bucket=0
 # The initial b6=0 entry is tested before skipping flagged entries. This
 # retains bucket0 in level0 even though that entry is the shadow template.
 if ins[0]['x']+ins[0]['depth']-player['depth']<cam:
  for index,item in enumerate(ins[1:],1):
   if defs[item['definitionIndex']]['flags']&(0x402000|1):continue
   project=item['x']+item['depth']-player['depth']
   if project<cam+width:bucket=index
   if project>=cam:break
 order=candidates[bucket]['instanceIds']
 def blit(image,x,y,cx,cy,cw,ch,label):
  if cw==0:cw=width
  if ch==0:ch=height
  left=max(cx,0,x);top=max(cy,0,y,40);right=min(cx+cw,width,x+image.width);end=min(cy+ch,height,y+image.height,bottom)
  if right<=left or end<=top:return
  canvas.alpha_composite(image.crop((left-x,top-y,right-x,end-y)),(left,top));calls.append([label,x,y,cx,cy,cw,ch])
 def background(layer):
  selected=layers[layer]['initialSegmentIndex']
  # q() is driven by player.x-camera/depth; k.b is player.x<<8.
  layer_cam=cam+player['depth'] if layers[layer]['parallaxShift']==0 else 0
  while selected<len(segs)-1 and segs[selected]['nativeEndX']+segs[selected]['depth']<layer_cam:selected+=1
  while selected>0 and segs[selected-1]['layer']==layer and segs[selected-1]['nativeEndX']+segs[selected-1]['depth']>=layer_cam:selected-=1
  first=True;x=0
  for q in segs[selected:]:
   if q['layer']!=layer:break
   bg=None if q['isGap'] else bgs[q['definitionIndex']]
   stride=1 if bg is None else bg['tileWidth'];count=q['repeatOrGapLength']
   if first:
    remaining=q['nativeEndX']+q['depth']-layer_cam
    if bg is not None:count=div(remaining,stride)+1
    x=remaining-count*stride;first=False
   if x>=width:break
   if bg is not None:
    y=40 if bg['flags']&1 else bottom-(bg['verticalOrigin']+q['depth'])-q['elevation']+shift
    top=max(y+bg['sourceY'],40);end=min(bottom,y+bg['tileHeight']);cliph=min(end-top,bg['tileHeight'])
    if cliph>0 and not(bg['flags']&64):
     for copy in range(max(0,min(count,(width-x+stride-1)//stride))):
      xx=x+copy*stride;blit(images[bg['imageIndex']],xx-bg['sourceX'],y,xx,top,stride+(bg['depthExtent']-1 if bg['flags']&8 else 0),cliph,f'bg{q["index"]}')
   x+=count*stride
  for item in ins:
   if defs[item['definitionIndex']]['flags']&0x400000 and item['layer']==layer:
    if not player_drawn and player['depth']>=item['depth']+item['extentDepth'] and player['elevation']<=item['elevation']+item['extentY']:
     isolated(player,player['layer'],'player')
    isolated(item,layer,'car')
 def isolated(item,layer,label):
  nonlocal current_layer
  previous=current_layer;current_layer=layer
  draw(item,label)
  current_layer=previous
 def advance(layer):
  nonlocal current_layer
  while current_layer<layer:
   current_layer+=1;background(current_layer)
 def draw(item,label='object'):
  nonlocal player_drawn
  definition=defs[item['definitionIndex']];flags=definition['flags'];state=item['stateBits']
  if flags&1:
   if item['index']!=player['index'] or player_drawn:return
  elif flags&0x7c000:
   if state>0:
    shadow=[x for x in ins if defs[x['definitionIndex']]['flags']&8192][-1]
    isolated(dict(shadow,x=item['x'],elevation=s16(item['elevation']-state),depth=item['depth']),current_layer,'shadow')
  elif state&256:return
  advance(item['layer'])
  x=item['x']-cam;y=bottom-(item['depth']+item['elevation'])+shift;dx=dy=0;count=1
  if flags&1:
   w=sprite['width'];h=sprite['height'];x=s16(x-sprite['ox']);y=s16(y-sprite['oy']);sx=sprite['sx'];sy=sprite['sy'];image=sprite['image'];player_drawn=True
  else:
   x=s16(x-(player['depth']-item['depth']));y=s16(y-definition['clipHeight']);w=definition['clipWidth'];h=definition['clipHeight'];sx=definition['sourceX'];sy=definition['sourceY'];image=definition['imageIndex']
   if flags&0x200000:sx=definition['clipWidth'] if item['x']+item['depth']<player['x']+player['depth'] else 0
   if item['extentX']>definition['extentX']:dx=definition['extentX'];count=div(item['extentX'],dx)
   elif item['extentY']>definition['extentY']:dy=definition['extentY'];count=div(item['extentY'],dy)
   elif item['extentDepth']>definition['extentDepth']:
    dx=dy=-definition['extentDepth'];count=div(item['extentDepth'],-dy);x=s16(x-(count-1)*dx);y=s16(y+(count-1)*dy)
  for copy in range(count):
   top=max(y,40);cliph=min(bottom,y+h)-top
   if cliph>0:blit(images[image],s16(x-sx),s16(y-sy),x,top,w,cliph,f'{label}{item["index"]}')
   x=s16(x+dx);y=s16(y-dy)
 def insert_before(item):
  definition=defs[item['definitionIndex']]
  if definition['flags']&2048:return False
  px=player['x'];pe=player['elevation'];pd=player['depth'];half=sprite['width']//2;px0=px-half;px1=px+half;pe1=pe+sprite['height']
  ox=item['x'];oe=item['elevation'];od=item['depth'];ox1=ox+item['extentX']-1;oe1=oe+item['extentY']-1;od1=od+item['extentDepth']-1
  if px0+pd+2*half<ox+od or px0+pd>ox+od+max(item['extentX'],definition['clipWidth'])+item['extentDepth'] or pe+pd+sprite['height']<oe+od or pe+pd>oe+od+max(item['extentY'],definition['clipHeight'])+item['extentDepth']:return False
  mask=(1 if px0<=ox1 and px1>=ox else 0)|(2 if pe<=oe1 and pe1>=oe else 0)|(4 if pd<=od1 and pd>=od else 0)
  return [pd>od1,pd>od1 and pe<oe1,px1<ox and pd>od1,pd>od1,px1<ox and pe<oe1,pe1<oe,px1<ox,px<ox][mask]
 background(0)
 for index in order:
  item=ins[index]
  if item['stateBits']&1024:continue
  if not player_drawn and insert_before(item):draw(player,'player')
  draw(item)
 if not player_drawn:draw(player,'player')
 advance(len(layers)-1)
 final=canvas.crop((0,40,width,bottom));return final,dict(level=level,cameraX=cam,player=player['index'],bucket=bucket,frame=frame,order=order,drawCalls=calls,rgbaSha256=hashlib.sha256(final.tobytes()).hexdigest())

def main():
 parser=argparse.ArgumentParser(description=__doc__)
 parser.add_argument('export_directory',type=Path)
 parser.add_argument('--output',type=Path)
 parser.add_argument('--verify',action='store_true')
 parser.add_argument('--width',type=int,default=128)
 parser.add_argument('--height',type=int,default=160)
 args=parser.parse_args()
 assert 16<=args.width<=1024 and 80<args.height<=1024
 if args.output:args.output.mkdir(parents=True,exist_ok=True)
 reports=[]
 for level in range(7):
  image,report=render(args.export_directory,level,args.width,args.height)
  if args.verify:
   folder=args.export_directory/f'level_{level:02d}'
   actual=Image.open(folder/'scene_view.png').convert('RGBA');assert actual.size==image.size and actual.tobytes()==image.tobytes()
   view=json.loads((folder/'scene_view.json').read_text(encoding='utf-8'))
   assert view['cameraX']==report['cameraX'] and view['playerInstanceIndex']==report['player'] and view['adjacencyIndex']==report['bucket']
   assert view['spriteIndex']==report['frame'] and view['candidateOrder']==report['order']
   calls=[[('bg' if item['kind']=='background' else item['kind'])+str(item['sourceIndex']),item['imageX'],item['imageY'],item['clipX'],item['clipY'],item['clipWidth'],item['clipHeight']] for item in view['visibleDraws']]
   assert calls==report['drawCalls'],level
   assert 'zero elapsed time' in view['snapshot'] and 'pixels' not in view
  if args.output:
   image.save(args.output/f'level_{level:02d}.png')
   (args.output/f'level_{level:02d}.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
  reports.append({key:value for key,value in report.items() if key not in ('drawCalls','order')})
 print(json.dumps(reports,indent=2))

if __name__=='__main__':main()
