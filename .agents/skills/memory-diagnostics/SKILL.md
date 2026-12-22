---
name: memory-diagnostics
description: Use when diagnosing Javbuddy memory growth. Covers managed/native isolation, live counters, dumps, and analysis in the Linux container.
---

# .NET Memory Diagnostics & Leak Profiling Skill

This skill is how to diagnose high RAM usage, memory spikes, and leaks in Javbuddy, which runs on Linux (in Docker).

## 1. Core Diagnostic Methodology

When troubleshooting high memory usage in .NET, the first step is determining whether the leak is **Managed** (.NET GC heap) or **Native / Unmanaged** (C++ libraries, SkiaSharp, direct memory allocations, CRT heap):

```mermaid
flowchart TD
    A["Profile Process Memory"] --> B{"Compare Working Set vs Managed Heap"}
    B -->|"Working Set >> Managed Heap (e.g. 2GB vs 20MB)"| C["Native / Unmanaged Memory Leak"]
    B -->|"Managed Heap is High (e.g. >1.5GB)"| D["Managed Object Retention Leak"]
    
    C --> C1["Check native libraries (e.g. SkiaSharp, image decoders)"]
    C --> C2["Check if GC.AddMemoryPressure is missing"]
    C --> C3["Compare allocations with /proc/1/smaps_rollup and take a full dump"]
    
    D --> D1["Analyze with dotnet-dump: 'dumpheap -stat'"]
    D --> D2["Find roots with: 'gcroot <address>'"]
    D --> D3["Check EF Core change tracker / long-lived event handlers / UI caches"]
```

| Memory Area | `System.Runtime` counter | What It Means |
| :--- | :--- | :--- |
| **Working Set** | `dotnet.process.memory.working_set` | Physical RAM the process occupies. |
| **Managed Heap** | `dotnet.gc.last_collection.heap.size` (sum of the generations) | Managed objects, as of the last GC. |
| **Committed by the GC** | `dotnet.gc.last_collection.memory.committed_size` | What the GC holds from the OS, including free space. |
| **Native / Unmanaged** | working set − committed | Native libraries (Skia, SQLite), native allocators, thread stacks. |

---

## 2. Get the Tools into the Container

The image is chiseled: no SDK, no package manager, and no shell beyond `busybox`. Copy in the single-file builds of the diagnostics tools (`linux-arm64` on ARM), with `<container>` being the running Javbuddy container:

```bash
tools=$(mktemp -d)
curl -sSfL -o "$tools/dotnet-counters" https://aka.ms/dotnet-counters/linux-x64
curl -sSfL -o "$tools/dotnet-dump" https://aka.ms/dotnet-dump/linux-x64
chmod +x "$tools"/dotnet-*
docker cp "$tools/dotnet-counters" <container>:/tmp/
docker cp "$tools/dotnet-dump" <container>:/tmp/
```

Each `docker exec` of them needs `-e DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/bundle`, a writable folder for the bundle to unpack into. The app is PID 1.

---

## 3. Watch, Then Capture

```bash
# Live view (Ctrl+C to stop)
docker exec -it -e DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/bundle <container> \
  /tmp/dotnet-counters monitor -p 1 --counters System.Runtime

# Or record to a file while you reproduce
docker exec -e DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/bundle <container> \
  /tmp/dotnet-counters collect -p 1 --counters System.Runtime --duration 00:05:00 -o /tmp/counters.csv

# Dump once memory is high (--type Heap is enough for managed analysis; Full also has native memory)
docker exec -e DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/bundle <container> \
  /tmp/dotnet-dump collect -p 1 --type Heap -o /tmp/javbuddy.dmp
```

To catch a spike you can't time by hand, wait for the working set to pass a limit (2 GiB here), then run the dump command:

```bash
while kb=$(docker exec <container> /usr/bin/busybox awk '/^VmRSS/ {print $2}' /proc/1/status) && [ "$kb" -lt 2097152 ]; do
  sleep 1
done
```

A dump is hundreds of MB or more and holds whatever was in memory, API keys and passwords included: don't attach it to an issue, and delete it when done (`docker exec <container> /usr/bin/busybox rm /tmp/javbuddy.dmp`). Recreating the container removes the copied tools and any dump left in `/tmp`.

For a local `dotnet run`, install them with `dotnet tool install --global dotnet-counters` and `dotnet-dump`, and use the app's PID (`dotnet-counters ps`).

---

## 4. SkiaSharp / Image Processing Memory Best Practices

When handling bulk image decodes (e.g. 4K/8K images):

1. **Use `SKCodec` for Downscaling**:
   `SKBitmap.Decode()` uncompresses the full raw pixel buffer (8192×4096 = 134 MB RAM) even if downscaling to a 400px thumb.
   Instead, use `SKCodec.Create()` with `codec.GetScaledDimensions(scale)` to decode directly at the target sub-scale.
2. **Single-Pass Multi-Variant Generation**:
   If both a thumbnail (400px) and a full image (2560px) are needed, decode once into memory, encode the full WebP, downscale the in-memory bitmap, and encode the thumbnail WebP.
3. **Report Native Memory Pressure**:
   Always call `GC.AddMemoryPressure(width * height * 4)` and `GC.RemoveMemoryPressure(...)` in a `finally` block so the .NET runtime is aware of unmanaged native allocations.
4. **Cap Full-Image Dimensions**:
   Cap full-resolution caches (e.g., 2560px max edge at Quality 82) to avoid storing unneeded 8K bitmaps while maintaining 4K/retina visual quality.

---

## 5. Analyzing Dumps with `dotnet-dump`

Analyze inside the container (nothing else to install), or copy the dump out with `docker cp` and analyze it on a machine that has the .NET runtime.

```bash
docker exec -it -e DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/bundle <container> \
  /tmp/dotnet-dump analyze /tmp/javbuddy.dmp
```

```text
# Inside the dotnet-dump prompt:
> dumpheap -stat          # View object counts and heap breakdown
> dumpheap -min 100000    # Find all objects > 100KB
> gcroot <address>        # Find what references a leaked object
> clrthreads              # List active threads and stacks
> exit
```
