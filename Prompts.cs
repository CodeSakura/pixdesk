namespace PixDesk;

/// The default outpaint instructions. Cloud models get the full wording; the local SDXL
/// text encoders are CLIP, which hard-truncates at 77 tokens from the tail, so they get a
/// compressed variant that keeps every constraint inside that window.
internal static class Prompts
{
    internal const string Suffix=
        "Keep the whole original picture intact, uncropped and unstretched, with the same subjects, faces, colors, "+
        "lighting and details, and continue the scene naturally into the new areas at the sides or at the top and "+
        "bottom: the same environment, perspective, horizon, light direction, color grading, texture, depth of field "+
        "and style, so that no seam shows where the original ends. Do not add borders, frames, black bars, text or "+
        "watermarks, and do not repeat the main subject.";
    internal static string Canvas(bool widescreen)=>widescreen?"a widescreen 16:9 canvas":"a tall 9:16 canvas";
    // Cloud: instruction plus an optional extra description from the user.
    internal static string Cloud(bool widescreen,string hint)
    {
        string text=$"Outpaint this image: extend it beyond its original borders to fill {Canvas(widescreen)}. {Suffix}";
        string extra=hint.Trim();
        return extra.Length==0?text:$"{text} {extra}";
    }
    // Local: about 40 CLIP tokens including the target ratio, so the constraints survive
    // truncation even after the user's own description is prepended.
    internal static string Local(bool widescreen)=>
        $"outpaint, extend beyond the borders to {(widescreen?"16:9 widescreen":"9:16 tall")}, keep original unchanged, "+
        "same subject, face, colors, lighting, details, matching perspective and style, seamless, "+
        "no border, frame, text, watermark, no duplicate subject";
}
