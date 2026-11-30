import bpy, math
import os
# rabbit_lib.py must sit next to this file. If you run this from Blender's Text Editor,
# set LIB to the full path of rabbit_lib.py.
LIB = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'rabbit_lib.py') if '__file__' in globals() else 'rabbit_lib.py'
exec(open(LIB).read())

CH = ('r', 'l')

def _val(pose, bone, ch):
    d = pose.get(bone, {})
    return d.get(ch, (0.0, 0.0, 0.0))

def _cr(p0, p1, p2, p3, t):
    # Catmull-Rom (uniform)
    t2, t3 = t * t, t * t * t
    return 0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3)

def interp(keys, phase, bone, ch, cyclic):
    """keys: list of (phase 0..1, pose). cyclic: phase wraps; first key must be at 0."""
    n = len(keys)
    if cyclic:
        phase %= 1.0
        i = max(k for k in range(n) if keys[k][0] <= phase + 1e-9)
        t0 = keys[i][0]
        t1 = keys[(i + 1) % n][0] + (1.0 if i + 1 >= n else 0.0)
        t = (phase - t0) / (t1 - t0)
        idx = [(i - 1) % n, i, (i + 1) % n, (i + 2) % n]
    else:
        phase = min(max(phase, 0.0), 1.0)
        i = max(k for k in range(n) if keys[k][0] <= phase + 1e-9)
        if i >= n - 1:
            return _val(keys[-1][1], bone, ch)
        t = (phase - keys[i][0]) / (keys[i + 1][0] - keys[i][0])
        idx = [max(i - 1, 0), i, i + 1, min(i + 2, n - 1)]
    vs = [_val(keys[j][1], bone, ch) for j in idx]
    return tuple(_cr(vs[0][a], vs[1][a], vs[2][a], vs[3][a], t) for a in range(3))

def pose_from_keys(keys, phase, cyclic, offsets=None):
    offsets = offsets or {}
    bones = set()
    for _, p in keys:
        bones |= set(p)
    out = {}
    for b in bones:
        ph = phase - offsets.get(b, 0.0)
        out[b] = {ch: interp(keys, ph, b, ch, cyclic) for ch in CH}
    return out

def add(pose, bone, r=None, l=None):
    d = pose.setdefault(bone, {'r': (0, 0, 0), 'l': (0, 0, 0)})
    d.setdefault('r', (0, 0, 0)); d.setdefault('l', (0, 0, 0))
    if r:
        d['r'] = tuple(a + b for a, b in zip(d['r'], r))
    if l:
        d['l'] = tuple(a + b for a, b in zip(d['l'], l))

def clamp_ground(fn, floor=0.0):
    def g(f):
        p = fn(f)
        apply_pose(p)
        z = minz()
        if z < floor:
            h = p.setdefault('Hips', {'r': (0, 0, 0), 'l': (0, 0, 0)})
            l = h.get('l', (0, 0, 0))
            h['l'] = (l[0], l[1], l[2] + (floor - z))
        return p
    return g

def build_fn(name, fn, length, cyclic=True, step=1):
    old = bpy.data.actions.get(name)
    if old:
        bpy.data.actions.remove(old)
    if ARM.animation_data is None:
        ARM.animation_data_create()
    act = bpy.data.actions.new(name)
    act.use_fake_user = True
    ARM.animation_data.action = act
    last = length + 1 if cyclic else length
    frames = list(range(1, last + 1, step))
    if frames[-1] != last:
        frames.append(last)
    for f in frames:
        apply_pose(fn(f))
        for pb in ARM.pose.bones:
            pb.keyframe_insert('rotation_quaternion', frame=f, group=pb.name)
            pb.keyframe_insert('location', frame=f, group=pb.name)
    act.use_frame_range = True
    act.frame_start = 1
    act.frame_end = last
    act.use_cyclic = cyclic
    for fc in iter_fcurves(act):
        for kp in fc.keyframe_points:
            kp.interpolation = 'BEZIER'
            kp.handle_left_type = kp.handle_right_type = 'AUTO_CLAMPED'
        fc.update()
    return act

def sin01(t, period, ph=0.0):
    return math.sin(2 * math.pi * (t / period + ph))

def bump(t, center, width):
    """smooth 0..1..0 bump"""
    x = (t - center) / width
    if abs(x) >= 1:
        return 0.0
    return 0.5 * (1 + math.cos(math.pi * x))

def window(t, a, b, ramp):
    """smooth 0->1 between a..a+ramp, 1->0 between b-ramp..b"""
    def ss(x):
        x = min(max(x, 0), 1); return x * x * (3 - 2 * x)
    return ss((t - a) / ramp) * (1 - ss((t - (b - ramp)) / ramp))

# ------------------------------------------------------------------ RUN (gallop/bound)
RUN_LEN = 12
def P(**kw):
    return {k: dict(v) for k, v in kw.items()}

def body(hips, s1, s2, ch, neck, head, tail):
    return P(Hips={'r': (hips, 0, 0)}, Spine1={'r': (s1, 0, 0)}, Spine2={'r': (s2, 0, 0)}, Chest={'r': (ch, 0, 0)},
             Neck={'r': (neck, 0, 0)}, Head={'r': (head, 0, 0)}, Tail_0={'r': (tail, 0, 0)})

def legs(p, hind, front):
    for s in 'LR':
        if hind:
            set_leg(p, s, 'hind', hind)
        if front:
            set_leg(p, s, 'front', front)
    return p

def ears(p, a1, a2=None):
    for s in 'LR':
        p['Ear_%s_1' % s] = {'r': (a1, 0, 0)}
        p['Ear_%s_2' % s] = {'r': (a1 * 0.4 if a2 is None else a2, 0, 0)}
    return p

#                 hips  s1  s2  ch  neck head tail
run_gather = body(-6,   8,  8,  4, -12, -6, -10)
legs(run_gather, [205, 330, 182, 180], [290, 20, 330, 10, 20])
run_push = body(-10,  0,  0,  0,   6,  4, -16)
legs(run_push, [235, 0, 300, 320], [255, 310, 195, 185, 182])
run_ext = body(-6,  -6, -6, -3,   8, 10, -22)
legs(run_ext, [300, 345, 345, 350], [245, 300, 185, 180, 180])
run_front = body(8, -3, -2,  0,  -2, -4, -18)
legs(run_front, [330, 15, 0, 0], [275, 350, 230, 192, 182])
run_fpush = body(4,  3,  3,  2,  -6, -2, -14)
legs(run_fpush, [240, 40, 210, 190], [280, 15, 300, 340, 350])
run_gflight = body(0, 7,  7,  3, -10, -4, -12)
legs(run_gflight, [215, 15, 190, 185], [290, 20, 330, 10, 20])
for p, e in ((run_gather, -18), (run_push, -24), (run_ext, -30), (run_front, -22), (run_fpush, -24), (run_gflight, -28)):
    ears(p, e)
ground(run_gather, 0.0); ground(run_push, 0.0); ground(run_ext, 0.03)
ground(run_front, 0.0); ground(run_fpush, 0.0); ground(run_gflight, 0.03)
RUN_KEYS = [(0.0, run_gather), (0.17, run_push), (0.33, run_ext), (0.5, run_front), (0.66, run_fpush), (0.83, run_gflight)]
# mid-stance keys: bend the elbow / knee so legs never pass through a long straight-down pose
run_fmid = pose_from_keys(RUN_KEYS, 0.58, True)
for s in 'LR':
    set_leg(run_fmid, s, 'front', [278, 25, 268, 205, 182])
    set_leg(run_fmid, s, 'hind', [300, 60, 300, 330])
ground(run_fmid, 0.0)
run_hmid = pose_from_keys(RUN_KEYS, 0.085, True)
for s in 'LR':
    set_leg(run_hmid, s, 'hind', [220, 345, 215, 190])
    set_leg(run_hmid, s, 'front', [268, 345, 205, 215, 200])
ground(run_hmid, 0.0)
RUN_KEYS = [(0.0, run_gather), (0.085, run_hmid), (0.17, run_push), (0.33, run_ext), (0.5, run_front), (0.58, run_fmid),
            (0.66, run_fpush), (0.83, run_gflight)]
RUN_OFF = {}
for b in ('Thigh', 'Shin', 'Foot', 'Toes'):
    RUN_OFF[b + '_R'] = 0.03
for b in ('Shoulder', 'UpperArm', 'Forearm', 'Hand', 'Fingers'):
    RUN_OFF[b + '_R'] = 0.09
for b in ('Ear_L_1', 'Ear_R_1', 'Ear_L_2', 'Ear_R_2', 'Tail_0'):
    RUN_OFF[b] = 0.08  # follow-through
RUN_OFF['Ear_R_1'] = RUN_OFF['Ear_R_2'] = 0.11

def run_pose(f):
    ph = (f - 1) / RUN_LEN
    return pose_from_keys(RUN_KEYS, ph, True, RUN_OFF)

# ------------------------------------------------------------------ WALK (slow hop / lope)
WALK_LEN = 24
#               hips  s1  s2  ch neck head tail
w_rest  = body(0,    0,  0,  0,  0,   0,   0)
w_reach = body(-2,   0, -3, -2,  3,   2,  -3)
legs(w_reach, None, [266, 335, 200, 200, 190])
w_plant = body(-1,  -3, -4, -2,  5,   3,  -5)
legs(w_plant, None, [272, 345, 222, 192, 183])
w_push  = body(7,   -3, -3,  0, -2,  -2, -15)
legs(w_push, [220, 345, 215, 195], [282, 12, 250, 198, 183])
w_air   = body(4,    0,  0,  0, -3,  -1, -12)
legs(w_air, [235, 20, 205, 195], [284, 16, 245, 196, 183])
w_land  = body(-2,   4,  3,  0, -3,  -1,  -5)
legs(w_land, [208, 330, 182, 180], [286, 18, 236, 194, 183])
for p, e in ((w_rest, 0), (w_reach, -4), (w_plant, -6), (w_push, -12), (w_air, -10), (w_land, -2)):
    for s in 'LR':
        p['Ear_%s_1' % s] = {'r': (e, 0, 0)}
for p in (w_rest, w_reach, w_plant, w_push, w_air, w_land):
    ground(p, 0.0)
WALK_KEYS = [(0.0, w_rest), (0.18, w_reach), (0.36, w_plant), (0.54, w_push), (0.65, w_air), (0.78, w_land)]
WALK_OFF = {b + '_R': 0.07 for b in ('Shoulder', 'UpperArm', 'Forearm', 'Hand')}
WALK_OFF.update({b + '_R': 0.025 for b in ('Thigh', 'Shin', 'Foot')})
WALK_OFF.update({'Ear_L_1': 0.06, 'Ear_R_1': 0.09, 'Tail_0': 0.05})

def walk_pose(f):
    ph = (f - 1) / WALK_LEN
    return pose_from_keys(WALK_KEYS, ph, True, WALK_OFF)

# ------------------------------------------------------------------ IDLE
IDLE_LEN = 96
def idle_pose(f):
    t = f - 1
    p = {}
    br = sin01(t, 48)            # breathing, 2 breaths per loop
    add(p, 'Spine1', r=(0.8 * br, 0, 0))
    add(p, 'Spine2', r=(-1.2 * br, 0, 0))
    add(p, 'Chest', r=(-0.6 * br, 0, 0))
    add(p, 'Hips', l=(0, 0, 0.0015 * br))
    add(p, 'Belly_L', r=(0, 0, 1.5 * br)); add(p, 'Belly_R', r=(0, 0, -1.5 * br))
    # head looks around: left, then right
    look = 12 * window(t, 14, 44, 8) - 9 * window(t, 52, 84, 8)
    tilt = 4 * window(t, 14, 44, 8) - 3 * window(t, 52, 84, 8)
    add(p, 'Neck', r=(1.5 * br, 0, look * 0.4))
    add(p, 'Head', r=(-2 * window(t, 14, 44, 8), -tilt, look * 0.6))
    # nose twitch bursts
    tw = window(t, 0, 18, 3) + window(t, 58, 76, 3)
    add(p, 'Mouth', r=(5 * tw * math.sin(2 * math.pi * t / 4), 0, 0))
    add(p, 'Whisker_Upper_L', r=(3 * tw * math.sin(2 * math.pi * t / 4), 0, 0))
    add(p, 'Whisker_Upper_R', r=(3 * tw * math.sin(2 * math.pi * t / 4), 0, 0))
    # ears: slow sway + independent twitch / swivel
    add(p, 'Ear_L_1', r=(2 * sin01(t, 96, 0.1) - 14 * bump(t, 36, 5), 0, 18 * bump(t, 36, 7)))
    add(p, 'Ear_R_1', r=(2 * sin01(t, 96, 0.4) - 14 * bump(t, 70, 5), 0, -18 * bump(t, 70, 7)))
    add(p, 'Ear_L_2', r=(-6 * bump(t, 38, 5), 0, 0))
    add(p, 'Ear_R_2', r=(-6 * bump(t, 72, 5), 0, 0))
    add(p, 'Tail_0', r=(-12 * bump(t, 50, 4), 0, 0))
    return p

# ------------------------------------------------------------------ GRAZE
GRAZE_LEN = 96
graze_down = body(-12, 0, 4, 4, 34, 24, -4)
graze_down['Hips']['l'] = (0, 0, -0.02)
legs(graze_down, None, [278, 0, 232, 195, 183])
graze_up = body(-6, 0, 2, 2, 12, 4, -2)
legs(graze_up, None, [279, 2, 228, 193, 183])
for p, e in ((graze_down, -10), (graze_up, 4)):
    for s in 'LR':
        p['Ear_%s_1' % s] = {'r': (e, 0, 0)}
ground(graze_up, 0.0)

def blend(a, b, t):
    out = {}
    for n in set(a) | set(b):
        out[n] = {}
        for ch in CH:
            va = a.get(n, {}).get(ch, (0, 0, 0)); vb = b.get(n, {}).get(ch, (0, 0, 0))
            out[n][ch] = tuple(x + (y - x) * t for x, y in zip(va, vb))
    return out

def graze_pose(f):
    t = f - 1
    # head lifts up partially while chewing (frames ~40-72)
    lift = window(t, 40, 72, 10)
    p = blend(graze_down, graze_up, lift)
    # nibbling pecks while down
    down = 1.0 - lift
    peck = (0.5 - 0.5 * math.cos(2 * math.pi * t / 12)) * down
    add(p, 'Head', r=(5 * peck, 0, 6 * math.sin(2 * math.pi * t / 96) * down))
    add(p, 'Neck', r=(2 * peck, 0, 4 * math.sin(2 * math.pi * t / 96 + 0.5) * down))
    # chewing all the time
    chew = 0.5 - 0.5 * math.cos(2 * math.pi * t / 6)
    add(p, 'Jaw', r=(7 * chew, 0, 2 * math.sin(2 * math.pi * t / 6)))
    add(p, 'Mouth', r=(5 * chew, 0, 0))
    add(p, 'Whisker_Upper_L', r=(3 * chew, 0, 0)); add(p, 'Whisker_Upper_R', r=(3 * chew, 0, 0))
    add(p, 'Whisker_Lower_L', r=(3 * chew, 0, 0)); add(p, 'Whisker_Lower_R', r=(3 * chew, 0, 0))
    # ear flicks
    add(p, 'Ear_L_1', r=(-12 * bump(t, 22, 5), 0, 16 * bump(t, 22, 6)))
    add(p, 'Ear_R_1', r=(12 * lift - 12 * bump(t, 80, 5), 0, -16 * bump(t, 80, 6)))
    add(p, 'Ear_L_1', r=(12 * lift, 0, 0))
    # breathing
    br = sin01(t, 48)
    add(p, 'Spine1', r=(0.8 * br, 0, 0)); add(p, 'Spine2', r=(-1.0 * br, 0, 0))
    add(p, 'Tail_0', r=(-10 * bump(t, 58, 4), 0, 0))
    return p

# ------------------------------------------------------------------ JUMP (one shot, in place)
JUMP_LEN = 40
j_rest = {}
#                hips  s1  s2  ch neck head tail
j_crouch = body(2,    4,  3,  0, -6,  -4,  -8)
j_crouch['Hips']['l'] = (0, 0, -0.01)
j_push = body(-12,  -3, -3, -2,  8,   6, -15)
legs(j_push, [235, 0, 300, 320], [262, 310, 200, 190, 184])
j_launch = body(-20, -6, -6, -4, 12,  10, -25)
legs(j_launch, [290, 340, 320, 330], [250, 300, 190, 185, 182])
j_apex = body(-4,   -5, -4, -2,  5,   3, -20)
legs(j_apex, [310, 350, 345, 350], [245, 300, 185, 180, 180])
j_desc = body(10,   -2,  0,  0, -4,  -6, -15)
legs(j_desc, [250, 20, 215, 200], [265, 315, 230, 200, 185])
j_fland = body(12,   5,  5,  0, -10, -8, -10)
legs(j_fland, [230, 30, 205, 195], [275, 350, 228, 194, 183])
j_hland = body(3,    5,  3,  0, -3,  -2,  -4)
legs(j_hland, [205, 330, 183, 180], [283, 12, 228, 192, 184])
j_settle = body(-1,  0,  0,  0,  0,   1,   0)
for p, z in ((j_push, 0.0), (j_launch, 0.0), (j_fland, 0.0), (j_hland, 0.0), (j_settle, 0.0)):
    ground(p, z)
_take = j_launch['Hips']['l'][2]
j_apex['Hips']['l'] = (0, 0, _take + 0.12)
j_desc['Hips']['l'] = (0, 0, _take + 0.06)
for p, ear in ((j_crouch, -18), (j_push, -26), (j_launch, -35), (j_apex, -38), (j_desc, -30), (j_fland, -10), (j_hland, 6), (j_settle, -3)):
    for s in 'LR':
        p['Ear_%s_1' % s] = {'r': (ear, 0, 0)}
        p['Ear_%s_2' % s] = {'r': (ear * 0.3, 0, 0)}
JUMP_KEYS = [(0 / 39, j_rest), (7 / 39, j_crouch), (9 / 39, j_push), (11 / 39, j_launch), (17 / 39, j_apex), (23 / 39, j_desc),
             (26 / 39, j_fland), (30 / 39, j_hland), (35 / 39, j_settle), (39 / 39, j_rest)]
JUMP_OFF = {'Ear_L_1': 0.03, 'Ear_R_1': 0.035, 'Ear_L_2': 0.045, 'Ear_R_2': 0.05, 'Tail_0': 0.03}

def jump_pose(f):
    ph = (f - 1) / (JUMP_LEN - 1)
    return pose_from_keys(JUMP_KEYS, ph, False, JUMP_OFF)

ANIMS = {
    'Rabbit_Idle':  (idle_pose, IDLE_LEN, True, 2),
    'Rabbit_Walk':  (walk_pose, WALK_LEN, True, 1),
    'Rabbit_Run':   (run_pose, RUN_LEN, True, 1),
    'Rabbit_Graze': (graze_pose, GRAZE_LEN, True, 2),
    'Rabbit_Jump':  (jump_pose, JUMP_LEN, False, 1),
}
