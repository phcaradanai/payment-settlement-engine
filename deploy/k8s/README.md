# Kubernetes

The same images as the Compose stack, with two copies of the API and two workers. Kafka is left out; the worker then hands events to the notification sender directly.

```sh
make up                                   # builds the images; load them into your cluster
kubectl create namespace pse
kubectl -n pse create secret generic pse-secrets --from-env-file=.env
kubectl apply -k deploy/k8s
kubectl -n pse port-forward svc/api 18080:8080
```

There is no ingress and no TLS here on purpose: this is a sandbox that lists its own demo sign-ins. Do not expose it.

Checked on 2026-12-30: `kubeconform -strict` accepts all 15 resources, and on a throwaway single-node k3s 1.34 cluster everything started, a payment with a lost capture reply was recovered and refunded, and all 19 ledger checks passed. It has not run on a real or multi-node cluster.

The API logs refused connections and the worker logs failed sign-ins until the `setup` job has created the application role. That is expected in the first seconds.
