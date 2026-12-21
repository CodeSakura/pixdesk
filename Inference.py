"""Offline SDXL worker. The host owns the canvas, source pixels and all user files."""
import os
import sys
import json
import secrets
import shutil
import tempfile
from pathlib import Path

os.environ.update(HF_HUB_OFFLINE="1", TRANSFORMERS_OFFLINE="1", HF_HUB_DISABLE_TELEMETRY="1",
                  HF_HUB_DISABLE_PROGRESS_BARS="1", TOKENIZERS_PARALLELISM="false")


def load_illustrious(job, pipeline, dtype):
    # Reuse the installed SDXL tokenizers and architecture definitions only.
    # V2 carries its own UNet, VAE and both text encoders in the checkpoint.
    with tempfile.TemporaryDirectory(dir=".") as tmp:
        source, root = Path(job["model"]), Path(tmp)
        shutil.copyfile(source / "model_index.json", root / "model_index.json")
        for folder in ("tokenizer", "tokenizer_2", "text_encoder", "text_encoder_2", "unet", "vae", "scheduler"):
            (root / folder).mkdir()
            for f in (source / folder).iterdir():
                if f.suffix in (".txt", ".json"):
                    shutil.copyfile(f, root / folder / f.name)
        for name, settings in (("unet", {"in_channels": 4}), ("vae", {"force_upcast": True})):
            path = root / name / "config.json"
            config = json.loads(path.read_text(encoding="utf-8"))
            config.update(settings)
            path.write_text(json.dumps(config), encoding="utf-8")
        pipe = pipeline.from_single_file(job["checkpoint"], config=str(root.resolve()),
                                         torch_dtype=dtype, local_files_only=True,
                                         use_safetensors=True, add_watermarker=False)
        if pipe.unet.config.in_channels != 4:
            raise RuntimeError("Unexpected Illustrious UNet format")
        return pipe


def run():
    job = json.loads(sys.stdin.buffer.readline())
    print(3, flush=True)
    import torch
    if not torch.cuda.is_available():
        raise RuntimeError("NO_CUDA")
    from diffusers import StableDiffusionXLInpaintPipeline, DPMSolverMultistepScheduler
    from PIL import Image
    if torch.cuda.mem_get_info()[0] < 6200 * 1024**2:
        raise RuntimeError("CUDA_MEMORY")
    torch.set_num_threads(4)
    print(10, flush=True)
    anime = bool(job.get("checkpoint"))
    if anime:
        pipe = load_illustrious(job, StableDiffusionXLInpaintPipeline, torch.float16)
    else:
        pipe = StableDiffusionXLInpaintPipeline.from_pretrained(
            job["model"], variant="fp16", torch_dtype=torch.float16, use_safetensors=True,
            local_files_only=True, add_watermarker=False)
    pipe.scheduler = DPMSolverMultistepScheduler.from_config(
        pipe.scheduler.config, algorithm_type="dpmsolver++", use_karras_sigmas=True)
    pipe.set_progress_bar_config(disable=True)
    pipe.enable_model_cpu_offload()
    pipe.vae.enable_tiling()
    print(20, flush=True)
    tiles = job.get("tiles") or [{"id": "canvas", "hint": ""}]
    # The host sends a compressed instruction (CLIP truncates at 77 tokens); keep it behind
    # the user's own words so a longer description cannot push it out.
    base = (job.get("prompt") or "").strip()

    def describe(*parts):
        return ", ".join(s for s in parts if s)

    setting = ("coherent continuation of existing clothing and body, natural anatomy, "
               "matching perspective, consistent character design" if job["subject"]
               else "uninterrupted scenery, matching colors, extended background, continuous fine details")
    prompt = describe(job["hint"], base, setting,
                      "matching light and colors, consistent fine linework, high quality") if base else \
             describe(job["hint"], "anime illustration, seamless continuation of the scene",
                      setting, "matching light and colors, consistent fine linework, high quality")
    negative = ("text, signature, watermark, caption, collage, split view, frame, border, cropped panel, "
                "duplicate, reflection, mirrored image, extra head, extra limbs, deformed, noise, blurry, low quality")
    if not job["subject"]:
        negative += ", new character, additional person, face, portrait, floating objects, white space, gray bar"
    def step(pipeline, index, timestep, kwargs):
        percent = (number + (index + 1) / pipeline.num_timesteps) / len(tiles)
        print(21 + int(68 * percent), flush=True)
        return kwargs

    for number, tile in enumerate(tiles):
        name = tile["id"]
        detail = name != "canvas"
        image = Image.open(name + ".png").convert("RGB")
        mask = Image.open(name + "-mask.png" if detail else "mask.png").convert("L")
        local = tile.get("hint", "")
        description = prompt
        strength = 0.84 if job["subject"] else 0.74
        if detail:
            # Keep user instructions first within CLIP's short context.
            focus = ("natural anatomy, precise contours, matching folds" if job["subject"]
                     else "consistent perspective, straight structural lines, matching textures")
            description = describe(local, focus, base) if base else \
                          describe(local, "anime illustration", focus,
                                   "seamless continuation, crisp fine ink lines, matching light and color")
            strength = 0.89 if job["subject"] else 0.76
        if anime:
            # Four-channel models preserve the surrounding latents at every step.
            # Denoise the stretched color guide enough to break up repeated lines.
            style = ("natural anatomy, clothing folds" if job["subject"]
                     else "scenery, background details, consistent perspective")
            description = describe(local or job["hint"], base, style,
                                   "clean lineart, matching lighting") if base else \
                          describe(local or job["hint"], "masterpiece, best quality, anime coloring",
                                   style, "clean lineart, detailed shading, matching lighting")
            strength = 0.84 if job["subject"] else 0.79
        with torch.inference_mode():
            result = pipe(prompt=description, negative_prompt=negative, image=image, mask_image=mask,
                          width=image.width, height=image.height, strength=strength,
                          num_inference_steps=54 if detail else 34, guidance_scale=5.0 if anime else 4.5,
                          generator=torch.Generator("cpu").manual_seed(secrets.randbits(32)),
                          callback_on_step_end=step, output_type="pil").images[0]
        if result.size != image.size or all(hi == 0 for _, hi in result.getextrema()):
            raise RuntimeError("INVALID_OUTPUT")
        result.save(name + "-out.png" if detail else "prediction.png")
    print(92, flush=True)


if __name__ == "__main__":
    run()
