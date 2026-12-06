# Media edge

Production HLS is served from private Cloudflare R2 through an edge endpoint. The API grants and renews short-lived playback access. The edge validates access before serving a cached or stored segment. Uploads use presigned URLs to object storage. Local Compose uses an S3-compatible store.

Implementation belongs with the Media and Playback features. Keep R2 private until the gateway can enforce access on both cache hits and misses.
