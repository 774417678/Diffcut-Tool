"""Draw the original Diffcut gamepad mascot with cubic curves; Pillow only."""
from pathlib import Path
from math import sin, cos, pi
from PIL import Image, ImageDraw

S = 6
im = Image.new('RGBA', (300*S, 258*S))
d = ImageDraw.Draw(im)
line = '#382D51'
hood = '#51436F'
hem = '#9180BB'
hair = '#80669D'
light = '#B79ADA'
shade = '#5C467B'
gold = '#FFD789'
skin = '#FFE4D9'
white = '#FFF8F4'


def path(fill, data, stroke=line, width=3):
    points = []
    for row in data.split(';'):
        xy = [float(n) for n in row.split()]
        if len(xy) == 2:
            points.append(xy)
        else:
            a, b = points[-1]
            u, v, w, h, x, y = xy
            for k in range(1, 33):
                t = k/32
                r = 1-t
                points.append((a*r**3+3*u*t*r*r+3*w*t*t*r+x*t**3, b*r**3+3*v*t*r*r+3*h*t*t*r+y*t**3))
    coords = [(round(x*S), round(y*S)) for x, y in points]
    if fill:
        d.polygon(coords, fill=fill)
        coords.append(coords[0])
    if stroke:
        d.line(coords, fill=stroke, width=round(width*S), joint='curve')
        if not fill:
            for x, y in [points[0], points[-1]]:
                dot(x, y, width/2, width/2, stroke)


def dot(x, y, rx, ry, fill, border=None, width=2):
    d.ellipse(((x-rx)*S, (y-ry)*S, (x+rx)*S, (y+ry)*S), fill, border, round(width*S))


def star(x, y, r, c, edge=None):
    path(c, ';'.join(f'{x+r*(.38 if i%2 else 1)*cos(pi*i/4)} {y+1.24*r*(.38 if i%2 else 1)*sin(pi*i/4)}' for i in range(8)), edge, 1.5)

# One curled tail with a lighter tip.
path(hood,'205 259;276 257 268 208 255 195;234 176 241 139 269 143;303 147 310 215 258 254;243 271 203 274 205 259')
path('#C6ACE9','246 175;236 155 251 138 269 143;282 145 289 157 291 174;278 166;274 175;264 167;260 177',line,2.4)
path(None,'255 156;261 150 272 152 275 158',white,2.6)
# Cloak silhouette and oversized folded ears.
path(hood,'23 149;23 78 53 29 116 24;174 0 249 56 254 138;262 169 244 197 218 203;246 215 247 244 259 270;19 270;23 232 38 211 58 201;26 199 13 174 23 149',line,4)
path('#352E50','30 147;42 72 84 30 155 38;220 46 243 121 238 150;224 219 47 232 30 147',None)
path(hood,'36 94;18 74 12 11 20 7;28 1 86 30 98 50;82 70',line,4)
path('#E9A7BF','40 77;33 61 24 29 28 22;48 29 72 43 80 52;59 62',line,2.4)
path('#FFE4E1','49 77;37 55;48 59;45 45;69 52;61 44;84 56',None)
path(hood,'177 42;206 20 239 8 247 12;257 16 249 68 239 98;214 79',line,4)
path('#E9A7BF','196 48;212 35 232 27 238 26;241 36 237 59 231 80;206 65',line,2.4)
path('#FFE4E1','194 54;214 39;212 49;229 45;226 56;237 55;226 77',None)
path(hood,'26 126;34 63 73 23 126 22;183 16 229 51 246 112;223 83 202 80 174 65;95 46 55 77 26 126',None)
path(None,'44 84;87 9 191 18 226 80',hem,4)
path(None,'82 44;91 40 108 35 118 35','#C4B3DD',2.2)
# Hair, jaw, ears and face.
path(shade,'49 106;46 49 136 34 176 53;224 68 241 116 227 163;230 180 246 185 248 184;234 204 209 198 197 194;182 226 80 221 60 193;53 206 34 200 28 190;45 191 47 154 49 106',line,3.5)
path(skin,'76 106;87 71 177 61 201 108;229 158 204 194 138 198;86 199 47 172 76 106',line,3.2)
path('#F4BCC4','69 142;94 141 118 112 130 97;157 142 184 142 201 142;202 114;153 77;93 84',None)
for x in (95,170):
    dot(x,144,19,22,white)
    dot(x-2,143,14.9,21,line)
    dot(x-2,144,12.8,18.5,'#7750A4')
    dot(x-2,152,11.3,10.4,'#CE93D2')
    dot(x-2,155,9,6,gold)
    dot(x-2,140,7.8,14,'#493263')
    dot(x-7,135,5,5,white)
    star(x+3,150,4,white)
    dot(x-7,155,1.9,2.1,white)
    dot(x-12 if x<130 else x+12,166,11,4.5,'#FFB8B7')
    for offset in (-4,0,4):
        xx=x+offset+(-12 if x<130 else 12)
        path(None,f'{xx+1} 164;{xx-1} 168','#ED8C9A',1.3)
path(line,'73 141;70 132;64 127;72 128;69 120;78 126;89 117 105 118 113 130;101 124 83 121 73 141',line,1.7)
path(line,'151 130;159 118 178 117 186 125;196 119;193 126;201 123;191 134;189 141;181 122 164 125 151 130',line,1.7)
path(None,'123 174;124 178 130 178 132 174;135 179 141 178 142 174',line,2.2)
# Layered fringe and side locks.
path(hair,'126 46;101 39 57 54 47 107;44 124 41 132 30 134;36 141 45 140 51 138;40 165 57 198 87 190;70 180 71 143 76 123;103 118 114 100 117 93;120 110 124 122 145 131;141 124 139 116 140 108;159 120 181 121 185 116;181 114 175 106 172 98;183 112 191 119 198 121;200 138 194 170 182 185;202 182 215 173 219 155;222 164 228 166 234 168;227 152 230 131 226 114;221 76 192 39 150 44;137 43 134 45 126 46',line,3.1)
path(shade,'54 131;51 157 67 177 74 181;69 161 70 132 74 121;85 119 107 109 117 89;95 113 72 116 54 131',None)
path(shade,'191 180;205 166 213 133 208 118;218 139 211 171 191 180',None)
path(None,'75 120;65 123 60 125 56 128',line,2.1)
path(None,'119 70;107 100 91 104 83 109',shade,2.4)
path(None,'139 107;134 100 132 92 132 87',line,2)
path(None,'154 63;160 90 187 104 198 108',shade,2.2)
path(light,'65 92;73 75 95 64 108 64;96 70 92 80 88 88;83 82;80 89;77 85',None)
path(light,'138 70;151 65 173 68 182 76;172 77;175 82;160 77;161 83;151 79',None)
path(None,'78 76;82 73 87 70 90 69','#E3CFEB',3)
path(None,'161 71;167 71 170 73 172 74','#E3CFEB',2.8)
path(None,'131 49;129 34 134 16 154 9',line,3)
path(None,'133 50;139 32 167 24 178 36',line,2)
# Star pin, dangling bead, cloak folds and collar.
star(208,101,15,gold,line);star(208,101,6,white);star(193,88,6,white)
path(None,'222 111;223 135',line,1.6);dot(223,137,4,5,gold,line,1.7)
path(hem,'42 204;80 188 86 206 132 206;167 206 197 188 219 203;194 207 172 226 146 225;107 225 76 207 58 213',line,3)
path(None,'57 223;48 232 44 246 46 262',hem,3)
path(None,'205 224;220 232 223 243 225 261',hem,3)
path('#C487AF','133 210;117 198 96 189 98 214;95 229 106 231 134 218;156 231 168 228 166 211;165 190 141 203 133 210',line,2.5)
star(132,211,11,gold,line)
# Little handheld controller, two paws and buttons.
path('#E6DBF6','69 261;71 235 74 218 87 218;103 216 109 223 120 223;156 223;168 214 184 218 189 231;197 263',line,3.6)
path(line,'89 232;96 232;96 238;102 238;102 245;96 245;96 251;89 251;89 245;83 245;83 238;89 238',None)
dot(166,244,5.5,5.5,'#C77C9B',line,1.8);dot(177,234,5.5,5.5,gold,line,1.8)
star(132,241,7,'#9A81BE')
path(skin,'64 266;54 243 60 228 71 229;77 227 83 232 80 239;89 239 88 252 82 254;84 262',line,3)
path(skin,'187 265;182 255 183 247 190 244;185 234 190 229 196 230;207 230 213 245 207 265',line,3)
path(None,'73 242;77 239', '#D68A85',2);path(None,'190 245;196 243','#D68A85',2)
im.resize((600,516),Image.Resampling.LANCZOS).save(Path(__file__).with_name('Mascot.png'),optimize=True)
