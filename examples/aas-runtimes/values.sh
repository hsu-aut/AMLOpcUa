#!/usr/bin/env sh
# Asks an AAS repository three times, two seconds apart, for the values of the shell's
# submodel BoundValues (AAS API, Part 2, $value): a value that moves is kept live.
#   ./values.sh http://127.0.0.1:8080/api/v3.1   (FA³ST)
#   ./values.sh http://127.0.0.1:8081            (BaSyx with AAS-Camel-DMP)
set -e
base=${1:?give the repository base address}
# The submodel's id, base64url without padding, as Part 2 wants it.
id=$(printf '%s' "urn:aml:82a4a930-72cf-4ed9-a697-5c13c881ca98/sm/BoundValues" | base64 | tr '+/' '-_' | tr -d '=\n')
for i in 1 2 3; do
  curl -s "$base/submodels/$id/\$value" | tr -d ' \n'; echo
  sleep 2
done
