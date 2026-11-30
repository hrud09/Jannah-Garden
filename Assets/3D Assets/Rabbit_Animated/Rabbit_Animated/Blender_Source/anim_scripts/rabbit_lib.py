import bpy, math
from mathutils import Euler, Quaternion, Vector

ARM = bpy.data.objects['Rabbit_Armature']

def _R(name):
    return ARM.data.bones[name].matrix_local.to_quaternion()

def local_quat(name, deg):
    """deg = (x,y,z) rotation in ARMATURE space (rest frame). X+ = nose down / leg swings back."""
    Q = Euler([math.radians(a) for a in deg], 'XYZ').to_quaternion()
    R = _R(name)
    return R.inverted() @ Q @ R

def local_loc(name, v):
    R = _R(name)
    return R.inverted() @ Vector(v)

def reset_pose():
    for pb in ARM.pose.bones:
        pb.rotation_mode = 'QUATERNION'
        pb.rotation_quaternion = (1, 0, 0, 0)
        pb.location = (0, 0, 0)
        pb.scale = (1, 1, 1)

def apply_pose(pose):
    """pose: {bone: {'r':(x,y,z), 'l':(x,y,z)}}"""
    reset_pose()
    for n, d in pose.items():
        pb = ARM.pose.bones[n]
        if 'r' in d:
            pb.rotation_quaternion = local_quat(n, d['r'])
        if 'l' in d:
            pb.location = local_loc(n, d['l'])

ALL = [b.name for b in ARM.data.bones]

def both(d):
    out = {}
    for k, v in d.items():
        out[k + '_L'] = v
        out[k + '_R'] = v
    return out

def rest_abs(name):
    b = ARM.data.bones[name]
    v = b.tail_local - b.head_local
    return math.degrees(math.atan2(v.z, v.y))

HIND = ['Thigh', 'Shin', 'Foot', 'Toes']
FRONT = ['Shoulder', 'UpperArm', 'Forearm', 'Hand', 'Fingers']

def _pitch(pose, bones):
    return sum(pose.get(b, {}).get('r', (0, 0, 0))[0] for b in bones)

def set_leg(pose, side, kind, angles):
    """angles: absolute YZ-plane directions in degrees (180 = forward, 270 = down, 360/0 = back, 90 = up).
    Must be called after body pitch (Hips/Spine) is set in pose."""
    chain = HIND if kind == 'hind' else FRONT
    base = _pitch(pose, ['Hips']) if kind == 'hind' else _pitch(pose, ['Hips', 'Spine1', 'Spine2', 'Chest'])
    acc = base
    for bn, a in zip(chain, angles):
        n = '%s_%s' % (bn, side)
        loc = a - rest_abs(n) - acc
        loc = (loc + 180) % 360 - 180
        pose.setdefault(n, {})['r'] = (loc, 0, 0)
        acc += loc
    return pose

def ground(pose, target=0.0):
    """shift Hips z so the lowest vertex sits at `target`"""
    apply_pose(pose)
    dz = target - minz()
    h = pose.setdefault('Hips', {})
    l = h.get('l', (0, 0, 0))
    h['l'] = (l[0], l[1], l[2] + dz)
    return pose

def minz():
    bpy.context.view_layer.update()
    m = bpy.data.objects['Rabbit_Mesh']
    dg = bpy.context.evaluated_depsgraph_get()
    me = m.evaluated_get(dg).to_mesh()
    z = min(v.co.z for v in me.vertices)
    m.evaluated_get(dg).to_mesh_clear()
    return round(z, 4)

def build_action(name, keys, length, cyclic=True):
    """keys: list of (frame, pose_dict). Every bone gets keyed on every key frame
    (missing = rest) so poses are absolute and clips never inherit stray values."""
    old = bpy.data.actions.get(name)
    if old:
        bpy.data.actions.remove(old)
    if ARM.animation_data is None:
        ARM.animation_data_create()
    act = bpy.data.actions.new(name)
    act.use_fake_user = True
    ARM.animation_data.action = act
    for frame, pose in keys:
        apply_pose(pose)
        for pb in ARM.pose.bones:
            pb.keyframe_insert('rotation_quaternion', frame=frame, group=pb.name)
            pb.keyframe_insert('location', frame=frame, group=pb.name)
    act.use_frame_range = True
    act.frame_start = 1
    act.frame_end = length + 1 if cyclic else length
    act.use_cyclic = cyclic
    for fc in iter_fcurves(act):
        for kp in fc.keyframe_points:
            kp.interpolation = 'BEZIER'
            kp.handle_left_type = kp.handle_right_type = 'AUTO_CLAMPED'
        if cyclic:
            fc.modifiers.new('CYCLES')
        fc.update()
    return act

def iter_fcurves(act):
    # Blender 4.4+/5.x layered actions
    if hasattr(act, 'layers') and len(act.layers):
        for layer in act.layers:
            for strip in layer.strips:
                for cb in strip.channelbags:
                    for fc in cb.fcurves:
                        yield fc
    else:
        for fc in act.fcurves:
            yield fc

def mirror(d):
    """swap _L/_R"""
    out = {}
    for n, v in d.items():
        if n.endswith('_L') or '_L_' in n:
            m = n.replace('_L', '_R')
        elif n.endswith('_R') or '_R_' in n:
            m = n.replace('_R', '_L')
        else:
            m = n
        out[m] = v
    return out

def merge(*ds):
    out = {}
    for d in ds:
        for k, v in d.items():
            out[k] = dict(v)
    return out
