"""Builds src/Ferry.App/Assets/malaysia-map.json from Natural Earth 1:10m countries (public domain).

Source: https://www.naturalearthdata.com/downloads/10m-cultural-vectors/ (ne_10m_admin_0_countries as GeoJSON).
Usage:  python tools/make_malaysia_map.py ne_10m_admin_0_countries.geojson src/Ferry.App/Assets/malaysia-map.json
The projection below is the one MapLayout.Project uses; change both together.
"""
import json,sys,math
d=json.load(open(sys.argv[1],encoding='utf-8'))
X=lambda lo:36+(lo-99.4)*49.5
Y=lambda la:130+(7.5-la)*49.5
def rdp(p,e):
    if len(p)<3:return p
    (x1,y1),(x2,y2)=p[0],p[-1];L=math.hypot(x2-x1,y2-y1);m=0;k=0
    for i in range(1,len(p)-1):
        x,y=p[i];q=abs((y2-y1)*x-(x2-x1)*y+x2*y1-y2*x1)/L if L>1e-9 else math.hypot(x-x1,y-y1)
        if q>m:m,k=q,i
    return rdp(p[:k+1],e)[:-1]+rdp(p[k:],e) if m>e else [p[0],p[-1]]
def clip(p,ax,v,s):
    o=[]
    for i in range(len(p)):
        a,b=p[i-1],p[i];ia=s*(a[ax]-v)>=0;ib=s*(b[ax]-v)>=0
        if ia!=ib:
            t=(v-a[ax])/(b[ax]-a[ax]);o.append((a[0]+t*(b[0]-a[0]),a[1]+t*(b[1]-a[1])))
        if ib:o.append(b)
    return o
def area(p):return abs(sum(p[i-1][0]*p[i][1]-p[i][0]*p[i-1][1] for i in range(len(p))))/2
out={'my':'','nb':''};sys.setrecursionlimit(9999)
for f in d['features']:
    n=f['properties']['ADMIN']
    if n not in('Malaysia','Indonesia','Thailand','Brunei','Singapore','Philippines','Cambodia','Vietnam','Myanmar'):continue
    g=f['geometry'];ps=g['coordinates'] if g['type']=='MultiPolygon' else [g['coordinates']]
    for poly in ps:
        q=[(X(a),Y(b)) for a,b in poly[0]]
        for ax,v,s in((0,-20,1),(0,1080,-1),(1,-20,1),(1,640,-1)):
            q=clip(q,ax,v,s)
            if not q:break
        if len(q)<3 or area(q)<(2 if n=='Malaysia' else 12):continue
        h=len(q)//2;e=.35 if n=='Malaysia' else .8
        r=rdp(q[:h+1],e)[:-1]+rdp(q[h:]+[q[0]],e)[:-1]
        if len(r)<3:continue
        out['my' if n=='Malaysia' else 'nb']+='M'+'L'.join(f'{x:.1f} {y:.1f}' for x,y in r)+'Z'
json.dump(out,open(sys.argv[2],'w'));print({k:len(v) for k,v in out.items()})
