# Never built and used by nothing. It exists only for Dependabot (#21), which updates images in a
# Dockerfile but not the container images in workflow files. Its pull request moves this line;
# tools/check-idf-pins.sh then fails in CI and names the other places that have to follow, and the
# board test comes before the merge. A new digest under the same tag means that a published image
# was replaced: find out why first.
FROM espressif/idf:v6.1.1@sha256:2b4f966c37eaedc19542b0637a5f850b2eff9478d8e858192aa0073d92c2dc91
