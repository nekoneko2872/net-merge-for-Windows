"""Compare the same headroom/completion scoring on CPU and CUDA, including transfers.

Optional development benchmark; PyTorch is not a runtime dependency of NetMerge.
"""
import json
import time
from pathlib import Path

import torch

torch.set_num_threads(torch.get_num_threads())

def score(capacity, rate, busy, pending):
    available = torch.maximum(
        torch.clamp(capacity - rate, min=1) / (pending + 1),
        capacity / (busy + 1),
    )
    return (4 * 1024 * 1024 / available).sum(dim=1).argmin()

def measure(rows, loops):
    capacity = torch.tensor([[12_500_000., 12_500_000.], [7_500_000., 1_250_000.]]).repeat(rows // 2, 1)
    rate = capacity * .45
    busy = torch.full_like(capacity, 2)
    pending = torch.zeros_like(capacity)
    args = (capacity, rate, busy, pending)
    for _ in range(10):
        score(*args)
    begin = time.perf_counter()
    for _ in range(loops):
        score(*args).item()
    cpu_us = (time.perf_counter() - begin) * 1e6 / loops
    result = {"candidate_links": rows, "cpu_us": cpu_us}
    if torch.cuda.is_available():
        gpu_args = tuple(x.cuda() for x in args)
        for _ in range(10):
            score(*gpu_args).item()
        torch.cuda.synchronize()
        begin = time.perf_counter()
        for _ in range(loops):
            score(*gpu_args).item()
        result["cuda_resident_us"] = (time.perf_counter() - begin) * 1e6 / loops
        begin = time.perf_counter()
        for _ in range(loops):
            score(*(x.cuda() for x in args)).item()
        result["cuda_with_transfer_us"] = (time.perf_counter() - begin) * 1e6 / loops
    return result

result = {
    "torch": torch.__version__,
    "cpu_threads": torch.get_num_threads(),
    "cuda_devices": [torch.cuda.get_device_name(i) for i in range(torch.cuda.device_count())],
    "cases": [measure(2, 300), measure(32768, 50)],
    "scope": "PyTorch CPU vs CUDA for identical scoring, not Go routing latency or internet throughput",
}
Path("artifacts").mkdir(exist_ok=True)
Path("artifacts/routing-device-benchmark.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
print(json.dumps(result, indent=2))
