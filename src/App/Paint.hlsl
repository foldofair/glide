// Glide's paint on the graphics card: a firm core and around it a haze of fine flecks, as from a spray can.
// Two bodies (0 = at home, 1 = the one that works next to the pointer), three drops and the outline around a target.
cbuffer C : register(b0)
{
    float4 area;                     // the part of the screen that is drawn, in pixels: left, top, right, bottom
    float4 screen;                   // width and height in pixels, pixels per unit, how far shapes flow together
    float4 box[2];                   // middle and half size, in units of 1/96 inch
    float4 shape[2];                 // corner, how much of it is there, how much haze, how much shade
    float4 one[2], two[2], edge[2];  // main colour, light side, dense paint
    float4 ball[3];                  // middle, radius, which body it belongs to
    float4 halo;                     // the target: middle and half size
    float4 ring;                     // corner, half the thickness, how visible, how much the inside is tinted
    float4 words[2];                 // left, top, width, height in pixels
    float4 ink[2];                   // how visible
    float4 voice;                    // how far the edge swells, which one (1 = lower, -1 = upper), time
    float4 wash[2];                  // how far the paint inside has stayed behind, in units, its own time, how much it is stirred
};
Texture2D text0 : register(t0);
Texture2D text1 : register(t1);
Buffer<float4> flecks : register(t2); // middle and radius in pixels, how visible. A radius below zero: of the second body.

struct P { float4 at : SV_Position; float2 px : TEXCOORD0; };

P corner(uint i : SV_VertexID)
{
    P p;
    p.px = lerp(area.xy, area.zw, float2(i & 1, i >> 1));
    p.at = float4(p.px / screen.xy * float2(2, -2) + float2(-1, 1), 0, 1);
    return p;
}

float rounded(float2 p, float4 b, float r)
{
    r = min(r, min(b.z, b.w));
    float2 q = abs(p - b.xy) - b.zw + r;
    return length(max(q, 0)) + min(max(q.x, q.y), 0) - r;
}

float hash(float2 p) { float3 q = frac(p.xyx * .1031); q += dot(q, q.yzx + 33.33); return frac((q.x + q.y) * q.z); }
float speck(float2 p)
{
    float2 i = floor(p), f = p - i;
    f *= f * (3 - 2 * f);
    return lerp(lerp(hash(i), hash(i + float2(1, 0)), f.x), lerp(hash(i + float2(0, 1)), hash(i + 1), f.x), f.y) - .5;
}

// The grain is never the same for long: each grain changes softly into the next one, and each at a moment of its own.
float grains(float2 cell, float t)
{
    float age = t + hash(cell + 7) * 9, f = frac(age), k = floor(age);
    f *= f * (3 - 2 * f);
    return lerp(hash(cell + fmod(k, 97) * 17) - .5, hash(cell + fmod(k + 1, 97) * 17) - .5, f) / sqrt(f * f + (1 - f) * (1 - f));
}

// Slow eddies in the paint, without sources or sinks, in units per second.
float2 eddy(float2 p, float t)
{
    float a = cos(p.y * .085 + t * .5), b = cos(p.x * .062 - t * .43 + 1), c = cos(p.y * .043 - p.x * .027 - t * .31 + 2);
    return float2(a * 3 + c * 3.6, b * 3 + c * 2.26);
}

float4 write(float4 below, Texture2D t, int k, float2 px, float d)
{
    int2 at = int2(floor(px - words[k].xy));
    if (ink[k].x <= 0 || any(at < 0) || any(at >= int2(words[k].zw))) return below;
    float4 c = t.Load(int3(at, 0)) * (ink[k].x * saturate(.5 - d));
    return c + below * (1 - c.a);
}

float4 paint(P s) : SV_Target
{
    static const float Blur = 11, Grain = .8;
    float unit = screen.z, flow = screen.w;
    float2 p = s.px / unit;
    // The voice runs along the free edge of the body at home as one soft swell, and never reaches its corners.
    float along = clamp((p.x - box[0].x) / box[0].z, -1, 1), swell = voice.x * (1 - along * along) * (.5 + .3 * sin(along * 4.1 + voice.z * 5.3) + .2 * sin(along * 7.3 - voice.z * 7.9));
    float2 given = p - float2(0, voice.y * swell * saturate((p.y - box[0].y) * voice.y / box[0].w));
    float a = shape[0].y > .001 ? rounded(given, box[0], shape[0].x) : 1e4, b = shape[1].y > .001 ? rounded(p, box[1], shape[1].x) : 1e4;
    float near = saturate(.5 + (a - b) / flow), m = max(flow - abs(a - b), 0) / flow, d = min(a, b) - m * m * flow / 4, which = near;
    float room = lerp(min(box[0].z, box[0].w), min(box[1].z, box[1].w), near);
    [unroll] for (int i = 0; i < 3; i++)
        if (ball[i].z > .05)
        {
            float e = length(p - ball[i].xy) - ball[i].z;
            near = saturate(.5 + (d - e) / flow); m = max(flow - abs(d - e), 0) / flow;
            room = lerp(room, ball[i].z, near); which = lerp(which, ball[i].w, near);
            d = min(d, e) - m * m * flow / 4;
        }
    float outline = ring.z > 0 ? rounded(p, halo, ring.x) : 1e4;
    if (d > 26 && outline > 9) return 0;

    // Everything about the paint goes over softly from one body to the other.
    float2 qa = (p - box[0].xy) / max(box[0].zw, 24), qb = (p - box[1].xy) / max(box[1].zw, 24), q = lerp(qa, qb, which);
    float far = lerp(length((p - box[0].xy) / max(box[0].zw, 1)), length((p - box[1].xy) / max(box[1].zw, 1)), which);
    float3 main = lerp(one[0].rgb, one[1].rgb, which), light = lerp(two[0].rgb, two[1].rgb, which), dense = lerp(edge[0].rgb, edge[1].rgb, which);
    float there = lerp(shape[0].y, shape[1].y, which), mistUp = lerp(shape[0].z, shape[1].z, which), shade = lerp(shape[0].w, shape[1].w, which);

    // The grain floats in the paint of the body. It goes along with the eddies in it and stays behind a little when the
    // body moves. Two layers take turns, so that it never has to jump back and is as strong at every moment.
    float4 own = which > .5 ? wash[1] : wash[0];
    float2 middle = which > .5 ? box[1].xy : box[0].xy, stream = eddy(p - middle, own.z);
    float bit = 0, lump = 0, cloud = 0, both = 0;
    [unroll] for (int k = 0; k < 2; k++)
    {
        float turn = own.z / 2.822635 + k * .5, f = frac(turn), w = 1 - abs(2 * f - 1), seed = fmod(floor(turn), 53) * 13 + k * 700;
        float2 o = stream * (f - .5) * 2.8 + own.xy, g = floor(s.px - floor(middle * unit) - o * unit + 700) + seed;
        bit += w * grains(g + 91, own.z * 6.993425);
        lump += w * speck(g * .62 + 31);
        cloud += w * speck((p - middle - o * 2) * .045 + 40 + seed);
        both += w * w;
    }
    both = rsqrt(both); bit *= both; lump *= both; cloud *= both;
    float big = smoothstep(5, 24, room);

    // Light falls in from the upper left and the colour gathers towards the lower right, a little unevenly, and never quite at rest.
    float drift = sin(p.x * .021 + p.y * .013 + 1.1 + own.z * .33) + sin(p.y * .027 - p.x * .012 + 4 - own.z * .26);
    float fall = smoothstep(0, 1.2, dot(q - own.xy / 40, float2(.36, .4)) + .5 + drift * .09 + cloud * .34 * big);
    float core = smoothstep(0, 1, .5 - .6084 * d / max(min(2.4, room * .5), 1.3 / unit));

    // Around it the same paint in fine flecks, thinning outwards and reaching further at the lower right.
    float reach = min(Blur, room + 1.5) * lerp(.7, 1.3, smoothstep(-.9, 1.1, dot(q, float2(.45, .55)))) * lerp(1, 1.2, smoothstep(.9, 1.35, far)) * mistUp * (1 + .3 * cloud);
    float thin = saturate(1 - max(d, 0) / max(reach, .01)), mask = saturate(.5 + bit * .85 + lump * .6);
    float dust = saturate(.36 * pow(thin, 2.2) * lerp(1, 2 * mask, .6)) * saturate(mistUp * 4); // The flecks do the rest.

    // Inside, paint gathers along the edge and in the shade. The middle, where the words are, stays calm.
    float rimward = 1 - smoothstep(0, min(12, room * .8), -d), flecks = (bit * .7 + lump * .9) * Grain * big;
    float3 f = lerp(lerp(main, light, 1 - fall), dense, fall * fall * shade + rimward * rimward * .11 * fall);
    f += flecks * lerp(.035, .13, saturate(max(rimward * lerp(.6, 1, fall), fall * fall * .55))) + (hash(floor(s.px) + 17) - .5) / 255;
    float all_ = core + (1 - core) * dust;
    float4 c = float4(saturate(f) * core + saturate(lerp(f, dense, .08)) * (1 - core) * dust, all_) * there;

    // The outline is made the same way: a clear line with a breath of the same flecks.
    float line_ = abs(outline) - ring.y, mark = smoothstep(0, 1, .5 - .6084 * line_ / max(1.2, 1.3 / unit)), air = saturate(1 - max(line_, 0) / 5);
    mark = max((mark + (1 - mark) * .3 * air * air * lerp(1, 2 * mask, Grain)), ring.w * saturate(.5 - outline)) * ring.z;
    c += float4(edge[1].rgb, 1) * mark * (1 - c.a);

    c = write(c, text0, 0, s.px, a);
    return write(c, text1, 1, s.px, b);
}

// The flecks in the air around the bodies, see Spray.cs. They lie below the bodies.
struct F { float4 at : SV_Position; float2 q : TEXCOORD0; nointerpolation float2 size : TEXCOORD1; nointerpolation float3 tone : TEXCOORD2; };

F place(uint i : SV_VertexID, uint n : SV_InstanceID)
{
    F o;
    float4 f = flecks[n];
    int k = f.z < 0;
    o.size = float2(abs(f.z), f.w);
    o.q = (float2(i & 1, i >> 1) * 2 - 1) * (o.size.x + 1);
    o.tone = lerp(one[k].rgb, edge[k].rgb, .1 + .3 * frac(n * .618034));
    o.at = float4((f.xy + o.q) / screen.xy * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

float4 fleck(F f) : SV_Target
{
    float a = saturate(f.size.x + .5 - length(f.q)) * f.size.y;
    return float4(f.tone * a, a);
}
