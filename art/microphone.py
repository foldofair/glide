# The microphone of Glide as a small object: neutral clay, tinted later by the app. Two gestures, one picture each step:
# rise (it stands up when Glide is called) and lean (the head turns to the pointer, the stand stays planted).
#
#   blender -b --factory-startup -t 4 --python art\microphone.py -- <folder> 144 14 10
#
# The 24 pictures then lie side by side, 96 pixels each, in src\App\Microphone.png. See LittleMicrophone.cs.
import bpy, math, os, sys, time
from mathutils import Vector, Matrix


def tube(points, radii, mat, name='tube', old=None):
    """A line of any thickness at every point. The thickness runs out like a ball at both ends."""
    c = old.data if old else bpy.data.curves.new(name, 'CURVE')
    c.dimensions, c.bevel_depth, c.bevel_resolution, c.twist_mode = '3D', 1, 14, 'MINIMUM'
    c.use_fill_caps = True
    while len(c.splines):
        c.splines.remove(c.splines[0])
    s = c.splines.new('POLY')
    s.points.add(len(points) - 1)
    for p, q, r in zip(s.points, points, radii):
        p.co, p.radius = (*q, 1), max(r, .0005)
    s.use_smooth = True
    if old:
        return old
    o = bpy.data.objects.new(name, c)
    c.materials.append(mat)
    bpy.context.scene.collection.objects.link(o)
    return o


def walk(points, n):
    """n points at even distances along a line, and its length."""
    d = [0]
    for a, b in zip(points, points[1:]):
        d.append(d[-1] + (Vector(b) - Vector(a)).length)
    out, j = [], 0
    for i in range(n):
        t = d[-1] * i / (n - 1)
        while j < len(d) - 2 and d[j + 1] < t:
            j += 1
        f = (t - d[j]) / max(1e-9, d[j + 1] - d[j])
        out.append(Vector(points[j]).lerp(Vector(points[j + 1]), f))
    return out, d[-1]


def ends(s, length, r):
    """Thickness near an end: a half ball."""
    e = min(s, length - s)
    return r if e >= r else math.sqrt(max(0, r * r - (r - e) ** 2))


out, size, rises, leans = sys.argv[sys.argv.index('--') + 1], int(sys.argv[sys.argv.index('--') + 2]), int(sys.argv[sys.argv.index('--') + 3]), int(sys.argv[sys.argv.index('--') + 4])
for o in list(bpy.data.objects):
    bpy.data.objects.remove(o, do_unlink=True)
s, r = bpy.context.scene, bpy.context.scene.render
r.engine, s.cycles.device, s.cycles.samples, s.cycles.use_denoising = 'CYCLES', 'CPU', 160, False
r.resolution_x = r.resolution_y = size
r.film_transparent, r.use_persistent_data = True, True
r.image_settings.file_format, r.image_settings.color_mode = 'PNG', 'RGBA'
s.view_settings.view_transform = 'Standard'
cam = bpy.data.cameras.new('cam')
cam.type, cam.ortho_scale = 'ORTHO', 100
co = bpy.data.objects.new('cam', cam)
co.location = (0, 0, 300)
cam.clip_end = 900
s.collection.objects.link(co)
s.camera = co

w = bpy.data.worlds.new('air')
w.use_nodes = True
b = [n for n in w.node_tree.nodes if n.type == 'BACKGROUND'][0]
b.inputs[0].default_value, b.inputs[1].default_value = (1, 1, 1, 1), .12
s.world = w
for loc, wide, power in (((-95, 125, 130), 120, 330000), ((95, 10, 160), 180, 85000)):
    d = bpy.data.lights.new('l', 'AREA')
    d.size, d.energy = wide, power
    o = bpy.data.objects.new('l', d)
    o.location = loc
    o.rotation_euler = (-Vector(loc)).to_track_quat('-Z', 'Y').to_euler()
    s.collection.objects.link(o)


def clay(v, rough):
    m = bpy.data.materials.new('clay')
    m.use_nodes = True
    p = [n for n in m.node_tree.nodes if n.type == 'BSDF_PRINCIPLED'][0]
    p.inputs['Base Color'].default_value = (v, v, v, 1)
    p.inputs['Roughness'].default_value = rough
    return m


def line(points, radius, mat, n=90):
    pts, length = walk([Vector(p) for p in points], n)
    # Finer steps near the ends, so that they are round.
    return tube(pts, [ends(length * i / (n - 1), length, radius) for i in range(n)], mat)


shell, foot = clay(.62, .59), clay(.34, .66)
ys = [-13.5 + 55 * i / 239 for i in range(240)]
# One groove, wide enough to survive at the size of a sign.
dip = lambda y: 3.6 * max(0, 1 - abs((y - 6) / 2.3) ** 4)
head = [tube([Vector((0, y, 0)) for y in ys], [max(.01, ends(y + 13.5, 55, 17.5) - dip(y)) for y in ys], shell)]
arc = [(math.sin(a) * 28.5, 6 - math.cos(a) * 28.5, 0) for a in [math.radians(-92 + 184 * i / 60) for i in range(61)]]
stand = [line(arc, 4.3, foot, 200), line([(0, -20, 0), (0, -42, 0)], 4.3, foot), line([(-15, -42.5, 0), (15, -42.5, 0)], 4.3, foot)]
base = Matrix.Rotation(math.radians(7), 4, 'X')


def pose(rise, lean):
    up = Matrix.Translation((0, -42, 0)) @ Matrix.Rotation(math.radians(-82 * (1 - rise)), 4, 'X') @ Matrix.Translation((0, 42, 0))
    turn = Matrix.Translation((0, 4, 0)) @ Matrix.Rotation(math.radians(-15 * lean), 4, 'Z') @ Matrix.Rotation(math.radians(9 * lean), 4, 'X') @ Matrix.Translation((0, -4, 0))
    for o in stand:
        o.matrix_world = base @ up
    for o in head:
        o.matrix_world = base @ up @ turn


t = time.time()
os.makedirs(out, exist_ok=True)
for i in range(rises):
    pose(i / (rises - 1), 0)
    r.filepath = os.path.join(out, 'rise-%02d.png' % i)
    bpy.ops.render.render(write_still=True)
for i in range(1, leans + 1):
    pose(1, i / leans)
    r.filepath = os.path.join(out, 'lean-%02d.png' % i)
    bpy.ops.render.render(write_still=True)
print('DONE', round(time.time() - t, 1), 's')