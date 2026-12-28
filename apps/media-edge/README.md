# Media edge

HLS is stored in a private bucket. The API grants and renews short-lived playback leases and authorizes every playlist, key, and segment request. Nginx receives an internal redirect to a short-lived signed object request after authorization. The browser uses the same signed playback path for playlists and their relative links. Playback responses are private and bypass edge caching.

Production browser uploads use a presigned R2 PUT URL. Local Compose routes the corresponding signed PUT to RustFS. The application API authorizes the requests and handles metadata. Nginx and object storage handle transfer of playlists, keys and video segments. [Deployment configuration](../../docs/part-a-media-and-billing.md)
