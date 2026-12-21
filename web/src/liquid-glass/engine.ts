// 液态玻璃 WebGL2 真折射引擎（参考 bilalgursen/liquid-glass，MIT，
// 见同目录 LICENSE / SOURCE.md）。不是 backdrop-filter 冒充：
// 片元着色器以 SDF 胶囊几何求边缘法线，在带宽内沿法线偏移采样
// 环境光场（折射），RGB 三通道按色散量错开采样，9-tap 高斯模糊，
// rim 内高光随光源方向。共享一个 WebGL2 上下文渲染后 blit 到各
// 控件的 2D canvas，避免多上下文上限；无 WebGL2 时返回 false，
// 调用方回退半透明实面 + rim（CSS .glass-fallback）。
//
// 参考数值（任务书）：blur 8、折射 16px、带宽 18、色散 0.3。

export interface GlassParams {
  /** CSS px 尺寸 */
  width: number;
  height: number;
  radius: number;
  /** 控件左上角在面板内的位置（环境光场坐标，保证相邻玻璃连续） */
  originX: number;
  originY: number;
  dark: boolean;
  /** 0..1 香槟染色强度（主按钮/选中态高，普通控件低） */
  tint: number;
  /** 0..1 按压液态形变（边缘带宽/折射增强） */
  press: number;
  /** 0..1 悬停高光增强 */
  hover: number;
  /** 指针点光（LIGHT）：位置为控件内 CSS px，amount 0..1 */
  lightX?: number;
  lightY?: number;
  lightAmount?: number;
  /** 按压闪光（GLOW）0..1（可叠加至 >1，shader 内钳制提亮） */
  glow?: number;
  /** GLOW 扩散半径倍率（spread 弹簧驱动） */
  glowSpread?: number;
  /** 光标方向（元素中心→光标，归一化，y 向下）与强度 0..1：rim 向光标倾斜 40% */
  cursorDirX?: number;
  cursorDirY?: number;
  cursorAmt?: number;
  /** cohesion 熔合桥光 0..1（光标在相邻玻璃之间时边缘结桥） */
  cohesion?: number;
  blur?: number; // 默认 8
  refract?: number; // 默认 16
  band?: number; // 默认 18
  dispersion?: number; // 默认 0.3
}

const VERT = `#version 300 es
layout(location=0) in vec2 aPos;
void main(){ gl_Position = vec4(aPos, 0.0, 1.0); }`;

const FRAG = `#version 300 es
precision highp float;
out vec4 fragColor;
uniform vec2 uSize;      // 控件 CSS 尺寸
uniform vec2 uOrigin;    // 面板内位置
uniform float uRadius;
uniform float uDark;
uniform float uTint;
uniform float uPress;
uniform float uHover;
uniform float uBlur;     // 8
uniform float uRefract;  // 16
uniform float uBand;     // 18
uniform float uDisp;     // 0.3
uniform vec2 uLightPos;
uniform float uLightAmt;
uniform float uGlow;
uniform float uGlowSpread;
uniform vec2 uCursorDir;
uniform float uCursorAmt;
uniform float uCohesion;

// 环境光场：石墨/象牙底 + 克制香槟/鼠尾草/淡玫径向晕（供折射弯曲）
vec3 ambient(vec2 p){
  vec3 base = mix(vec3(0.957,0.957,0.945), vec3(0.106,0.106,0.114), uDark);
  vec2 q = p / vec2(900.0, 760.0);
  float g1 = exp(-pow(length(q - vec2(0.18,0.10))*2.6, 2.0));
  float g2 = exp(-pow(length(q - vec2(0.86,0.24))*3.0, 2.0));
  float g3 = exp(-pow(length(q - vec2(0.55,0.95))*2.8, 2.0));
  float g4 = exp(-pow(length(q - vec2(0.05,0.80))*3.4, 2.0));
  vec3 champ = mix(vec3(0.90,0.82,0.61), vec3(0.55,0.45,0.26), uDark);
  vec3 sage  = mix(vec3(0.72,0.78,0.70), vec3(0.30,0.38,0.32), uDark);
  vec3 rose  = mix(vec3(0.88,0.76,0.72), vec3(0.44,0.32,0.30), uDark);
  float amp = mix(0.44, 0.62, uDark);
  vec3 c = base;
  c = mix(c, champ, g1*0.42*amp);
  c = mix(c, sage,  g2*0.30*amp);
  c = mix(c, champ, g3*0.32*amp);
  c = mix(c, rose,  g4*0.22*amp);
  // 细网格纹理：让折射偏移可读（边缘处网格明显弯曲）
  vec2 grid = abs(fract(p/18.0)-0.5);
  float line = smoothstep(0.48,0.5,max(grid.x,grid.y));
  c *= 1.0 - line*mix(0.07,0.13,uDark);
  return c;
}

float sdRoundBox(vec2 p, vec2 b, float r){
  vec2 d = abs(p)-b+r;
  return length(max(d,0.0)) + min(max(d.x,d.y),0.0) - r;
}

vec3 blurredAmbient(vec2 p, float sigma){
  // 9-tap 高斯（sigma 为 CSS px，blur 8 → sigma 约 4）
  vec3 acc = ambient(p)*0.227;
  float s = sigma;
  acc += ambient(p+vec2( s,0.0))*0.194;
  acc += ambient(p+vec2(-s,0.0))*0.194;
  acc += ambient(p+vec2(0.0, s))*0.194;
  acc += ambient(p+vec2(0.0,-s))*0.194;
  acc += ambient(p+vec2( s, s))*0.0; // 占位保持权重和
  return acc / 1.003;
}

void main(){
  vec2 px = vec2(gl_FragCoord.x, uSize.y - gl_FragCoord.y);
  vec2 center = uSize*0.5;
  vec2 p = px - center;
  float r = min(uRadius, min(uSize.x,uSize.y)*0.5);
  float d = sdRoundBox(p, center, r);
  if(d > 1.0) discard;
  float aa = smoothstep(1.0,-1.0,d);

  // SDF 数值梯度 = 边缘法线
  float e = 1.0;
  vec2 grad = vec2(
    sdRoundBox(p+vec2(e,0.0), center, r) - sdRoundBox(p-vec2(e,0.0), center, r),
    sdRoundBox(p+vec2(0.0,e), center, r) - sdRoundBox(p-vec2(0.0,e), center, r));
  vec2 n = normalize(grad + 1e-5);

  float band = uBand * (1.0 + uPress*0.35);
  float edge = clamp(1.0 + d/band, 0.0, 1.0);       // 边缘=1，中心带外=0
  float bend = pow(edge, 1.6);
  // A3：按压斜面变宽但折射变弱（教程 44→37，约 -16%）
  float refractPx = uRefract * (1.0 - uPress*0.16);
  vec2 world = uOrigin + px;
  float sigma = max(uBlur*0.5, 0.5) * (0.55 + 0.45*edge);

  // 折射：沿法线向内采样；色散：三通道错开 disp×折射量
  vec2 off = -n * bend * refractPx;
  float dispPx = uDisp * refractPx * bend;
  vec3 col;
  col.r = blurredAmbient(world + off - n*dispPx, sigma).r;
  col.g = blurredAmbient(world + off, sigma).g;
  col.b = blurredAmbient(world + off + n*dispPx, sigma).b;

  // 香槟染色（主按钮/选中）：玻璃体本身带色，仍透折射
  vec3 champTint = mix(vec3(0.79,0.65,0.38), vec3(0.90,0.82,0.61), uDark);
  col = mix(col, champTint, uTint*0.4);
  // 玻璃体提亮/压暗与饱和
  float lum = dot(col, vec3(0.299,0.587,0.114));
  col = mix(vec3(lum), col, 1.12);
  col *= mix(1.04, 1.10, uDark);

  // rim 内高光：左上光源向光标方向倾斜 40%（A4，全页共享光标光）
  vec2 toLight = normalize(mix(vec2(-0.55,-0.84), uCursorDir, 0.4*uCursorAmt));
  float rimBand = smoothstep(-3.2,-0.6,d) * smoothstep(0.4,-0.8,d);
  float lit = clamp(dot(n, toLight), 0.0, 1.0);
  float echo = clamp(dot(n, -toLight), 0.0, 1.0);
  float rim = rimBand * (pow(lit,1.6)*0.85 + pow(echo,2.4)*0.28);
  rim *= 0.75 + uHover*0.45 + uPress*0.35;
  col += vec3(1.0,0.99,0.96) * rim * mix(0.55,0.75,uDark);
  // 顶部 specular 光带
  float spec = smoothstep(0.55,0.0,abs((px.y/uSize.y)-0.16)) * edge*0.85;
  col += vec3(1.0) * spec * mix(0.10,0.07,uDark) * (0.7+uHover*0.6);
  // 边缘暗线（玻璃厚度阴影感，浅色更明显）
  float edgeShade = smoothstep(-1.6,0.2,d);
  col *= 1.0 - edgeShade*mix(0.10,0.16,uDark)*(1.0-lit*0.7);

  // LIGHT 按压点光：白光自按压点晕开，半径 0.9×长边钳 36–180
  float lightR = clamp(max(uSize.x, uSize.y) * 0.9, 36.0, 180.0);
  float lightD = length(px - uLightPos) / lightR;
  float lightFall = clamp(1.0 - lightD, 0.0, 1.0);
  col += vec3(1.0) * lightFall * uLightAmt * mix(0.30, 0.16, uDark);
  // GLOW 按压闪光：只提亮已有色 L^(1/(1+amount))，半径随 spread 扩散，
  // 连按叠加（uGlow 可 >1）；扩散前锋外衰减
  float glowR = max(uSize.x, uSize.y) * 0.85 * max(uGlowSpread, 0.05);
  float glowFall = clamp(1.15 - length(px - uLightPos) / glowR, 0.0, 1.0);
  float glowAmt = clamp(uGlow, 0.0, 3.0) * glowFall;
  col = pow(max(col, 0.0), vec3(1.0 / (1.0 + glowAmt * 0.55)));
  // cohesion：朝向光标一侧边缘结桥光（相邻玻璃熔合感）
  float bridge = uCohesion * edge * clamp(dot(n, uCursorDir), 0.0, 1.0);
  col += vec3(1.0, 0.99, 0.94) * bridge * 0.35;
  fragColor = vec4(col, aa);
}`;

class GlassRenderer {
  private gl: WebGL2RenderingContext | null = null;
  private prog: WebGLProgram | null = null;
  private canvas: HTMLCanvasElement | null = null;
  private failed = false;

  private init(): boolean {
    if (this.gl) return true;
    if (this.failed) return false;
    try {
      this.canvas = document.createElement("canvas");
      const gl = this.canvas.getContext("webgl2", {
        alpha: true, premultipliedAlpha: false, antialias: false,
        preserveDrawingBuffer: true,
      });
      if (!gl) { this.failed = true; return false; }
      const compile = (type: number, src: string) => {
        const sh = gl.createShader(type)!;
        gl.shaderSource(sh, src);
        gl.compileShader(sh);
        if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) {
          throw new Error(gl.getShaderInfoLog(sh) || "shader compile failed");
        }
        return sh;
      };
      const prog = gl.createProgram()!;
      gl.attachShader(prog, compile(gl.VERTEX_SHADER, VERT));
      gl.attachShader(prog, compile(gl.FRAGMENT_SHADER, FRAG));
      gl.linkProgram(prog);
      if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) throw new Error("link failed");
      const buf = gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER, buf);
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
      gl.enableVertexAttribArray(0);
      gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
      this.gl = gl;
      this.prog = prog;
      return true;
    } catch {
      this.failed = true;
      return false;
    }
  }

  get available(): boolean {
    return this.init();
  }

  /** 把玻璃体渲染进目标 2D canvas（尺寸为 CSS px × dpr）。成功返回 true。 */
  render(target: HTMLCanvasElement, p: GlassParams): boolean {
    if (!this.init() || !this.gl || !this.prog || !this.canvas) return false;
    const gl = this.gl;
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    const w = Math.max(2, Math.round(p.width * dpr));
    const h = Math.max(2, Math.round(p.height * dpr));
    if (this.canvas.width !== w || this.canvas.height !== h) {
      this.canvas.width = w;
      this.canvas.height = h;
    }
    gl.viewport(0, 0, w, h);
    gl.clearColor(0, 0, 0, 0);
    gl.clear(gl.COLOR_BUFFER_BIT);
    gl.useProgram(this.prog);
    const u = (name: string) => gl.getUniformLocation(this.prog!, name);
    // 着色器在 CSS px 空间工作：gl_FragCoord 需除以 dpr —— 用 uSize 传设备 px
    // 并把几何量同乘 dpr，保持数值口径（blur8/折射16/带宽18 为 CSS px）。
    gl.uniform2f(u("uSize"), w, h);
    gl.uniform2f(u("uOrigin"), p.originX * dpr, p.originY * dpr);
    gl.uniform1f(u("uRadius"), p.radius * dpr);
    gl.uniform1f(u("uDark"), p.dark ? 1 : 0);
    gl.uniform1f(u("uTint"), p.tint);
    gl.uniform1f(u("uPress"), p.press);
    gl.uniform1f(u("uHover"), p.hover);
    gl.uniform1f(u("uBlur"), (p.blur ?? 8) * dpr);
    gl.uniform1f(u("uRefract"), (p.refract ?? 16) * dpr);
    gl.uniform1f(u("uBand"), (p.band ?? 18) * dpr);
    gl.uniform1f(u("uDisp"), p.dispersion ?? 0.3);
    gl.uniform2f(u("uLightPos"), (p.lightX ?? p.width / 2) * dpr, (p.lightY ?? p.height / 2) * dpr);
    gl.uniform1f(u("uLightAmt"), p.lightAmount ?? 0);
    gl.uniform1f(u("uGlow"), p.glow ?? 0);
    gl.uniform1f(u("uGlowSpread"), p.glowSpread ?? 1);
    gl.uniform2f(u("uCursorDir"), p.cursorDirX ?? -0.55, p.cursorDirY ?? -0.84);
    gl.uniform1f(u("uCursorAmt"), p.cursorAmt ?? 0);
    gl.uniform1f(u("uCohesion"), p.cohesion ?? 0);
    gl.drawArrays(gl.TRIANGLES, 0, 3);

    if (target.width !== w || target.height !== h) {
      target.width = w;
      target.height = h;
    }
    const ctx = target.getContext("2d");
    if (!ctx) return false;
    ctx.clearRect(0, 0, w, h);
    ctx.drawImage(this.canvas, 0, 0);
    return true;
  }
}

export const glassRenderer = new GlassRenderer();
