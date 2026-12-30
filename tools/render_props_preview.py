import zipfile,re,math,sys,os
sys.path.insert(0,r'E:\DeepSeek\workspace\sp2-ac5-tunnel\tools')
from build_assets import parse_obj
from PIL import Image, ImageDraw, ImageFont
z=zipfile.ZipFile(r'E:\DeepSeek\workspace\ac5-map-build\out\ac5_m27a.zip'); names=set(z.namelist()); xml=z.read('objects.xml').decode('utf-8','replace')
objs=[(float(a),float(b),float(c),d) for a,b,c,d in re.findall(r'<object x="([-0-9.eE]+)" y="([-0-9.eE]+)" z="([-0-9.eE]+)" file="([^"]+)"',xml)]
props=[]
for ox,oy,oz,p in objs:
 if not(-10500<=ox<=-7300 and -53000<=oz<23500 and p in names and 'transparent' not in p): continue
 vs,uvs,faces=parse_obj(z.read(p).decode('utf-8','replace'))
 if not vs: continue
 xs=[ox+v[0] for v in vs]; ys=[oy+v[1] for v in vs]; zs=[oz+v[2] for v in vs]
 wx=max(xs)-min(xs); hy=max(ys)-min(ys); lz=max(zs)-min(zs)
 if lz<400 or wx<110:
  props.append((p.split('/')[-1],ox,oy,oz,vs,faces,wx,hy,lz,min(ys),max(ys)))
props.sort(key=lambda r:r[3])
# rotation + painter renderer
def render(obj,size=150):
 name,ox,oy,oz,vs,faces,wx,hy,lz,ymin,ymax=obj
 xs=[v[0] for v in vs]; ys=[v[1] for v in vs]; zs=[v[2] for v in vs]
 cx=(min(xs)+max(xs))/2; cy=(min(ys)+max(ys))/2; cz=(min(zs)+max(zs))/2
 extent=max(wx,hy,lz,1.0)
 angY=math.radians(30); angX=math.radians(20)
 def proj(v):
  x=(v[0]-cx)/extent; y=(v[1]-cy)/extent; zz=(v[2]-cz)/extent
  x1=x*math.cos(angY)+zz*math.sin(angY); z1=-x*math.sin(angY)+zz*math.cos(angY)
  y2=y*math.cos(angX)-z1*math.sin(angX); z2=y*math.sin(angX)+z1*math.cos(angX)
  return x1,y2,z2
 im=Image.new('RGB',(size,size),(245,246,248)); dr=ImageDraw.Draw(im)
 polys=[]
 for mat,corners in faces:
  if len(corners)<3: continue
  pts3=[proj(vs[c[0]]) for c in corners]
  pts2=[(size/2+p[0]*size*0.42, size/2-p[1]*size*0.42) for p in pts3]
  # normal shading from local coords
  p0,p1,p2=vs[corners[0][0]],vs[corners[1][0]],vs[corners[2][0]]
  ax,ay,az=p1[0]-p0[0],p1[1]-p0[1],p1[2]-p0[2]; bx,by,bz=p2[0]-p0[0],p2[1]-p0[1],p2[2]-p0[2]
  nx,ny,nz=ay*bz-az*by,az*bx-ax*bz,ax*by-ay*bx
  nl=math.sqrt(nx*nx+ny*ny+nz*nz) or 1
  nz=abs(nz/nl) if False else nz/nl
  # two-sided light
  lit=abs(nx*0.35+ny*0.75+nz*0.45)/nl
  c=int(75+130*min(1,max(0,lit)))
  polys.append((sum(p[2] for p in pts3)/len(pts3), pts2, (c,c,c)))
 for depth,pts2,col in sorted(polys,key=lambda t:t[0]):
  dr.polygon(pts2,fill=col,outline=(40,40,45))
 return im
tile=170; cols=7; rows=(len(props)+cols-1)//cols
sheet=Image.new('RGB',(cols*tile,rows*tile),(255,255,255)); d=ImageDraw.Draw(sheet)
for i,o in enumerate(props):
 im=render(o,150); x=(i%cols)*tile+10; y=(i//cols)*tile+4; sheet.paste(im,(x,y))
 label='%s z%.0f'%(o[0].replace('object','').replace('.obj','#'),o[3])
 d.text(((i%cols)*tile+6,(i//cols)*tile+154),label,fill=(0,0,0))
out=r'E:\DeepSeek\workspace\sp2-ac5-tunnel\previews\props_sheet.png'; sheet.save(out)
print('props',len(props),'sheet',sheet.size,out)
for i,o in enumerate(props): print('%2d %s z%.0f dims %.0fx%.0fx%.0f y%.0f..%.0f'%(i,o[0],o[3],o[6],o[7],o[8],o[9],o[10]))
