# Deploying the engine to sites01

Every engine release is a tag (v1.2.3) that GitHub Actions builds into `ghcr.io/paulmooreparks/parkscomputing-engine:<tag>`, about 1.5 GB each. Four services on sites01 use that image, and each has its own tag variable in `/opt/sites/.env` (Table 1).

**Table 1** *Engine Services on sites01 and Their Tag Variables*

| Service | Variable in .env |
|---|---|
| parkscomputing | PARKSCOMPUTING_ENGINE_TAG |
| padmajairam | PADMAJAIRAM_ENGINE_TAG |
| padmajairam-staging | STAGING_ENGINE_TAG |
| xfer | ENGINE_TAG |

On 14 December 2026 sites01's disk filled to zero with old images and a release stopped halfway, because nothing removed the images that earlier deploys left behind. `Tools/sites01-engine.sh` is now the way to deploy, and it does the following (Table 2).

**Table 2** *What the Deploy Script Does*

| Step | Behaviour |
|---|---|
| Space check | Refuses to start with less than 5 GB free where Docker keeps its images, says how much is free, and changes nothing. |
| Switch | Copies `.env` to `.env.before-<service>-<tag>` (one file per service, so two sites moving to the same tag keep separate rollbacks), stops with a message if the service's tag variable is not in `.env`, sets the service's tag variable, pulls the image and recreates only that service. |
| Health wait | Waits up to three minutes (the image's healthcheck runs every 30 seconds after a 30-second start period) for the service to report healthy. If it does not, nothing is pruned and the message gives the rollback. |
| Prune | Removes engine images that no container uses (running or stopped), except the single newest unused one, which stays as a rollback. |

The prune only ever looks at `ghcr.io/paulmooreparks/parkscomputing-engine`, so PFO's images, volumes and containers are never touched. A tag that a container uses is never a candidate. Run it from a workstation with Windows OpenSSH in PowerShell:

```
Get-Content Tools\sites01-engine.sh -Raw | ssh sites01 'bash -s -- deploy padmajairam-staging v1.0.12'
Get-Content Tools\sites01-engine.sh -Raw | ssh sites01 'bash -s -- prune --dry-run'
```

`space [GB]` and `prune [--dry-run]` also run on their own. The Claude adapter's volume still needs its once-per-release install from the new image (see `chat-design.md`) when the release changes the adapter's lockfile.

Rolling back means setting the service's tag variable back to its old value (or copying its `.env.before-<service>-<tag>` file over `.env`) and recreating the service. The prune keeps only the newest unused image, not one for each site, so a rollback to a pruned tag pulls it again from ghcr.io.
