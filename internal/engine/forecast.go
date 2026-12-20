package engine

import (
	"math"
	"strings"
	"time"
)

const workloadHistoryLimit = 4096
const defaultWorkloadBytes = 4 << 20
const confidentMinority = .2  // at most 20% of the bytes in the opposite direction
const directionConfidence = 3 // consecutive substantial flows in the same direction

type workloadHistory struct {
	Bytes, DownloadFraction float64
	Samples                 uint32
	directionStreak         int8 // positive for downloads, negative for uploads
}
type workloadForecast struct{ Bytes, DownloadFraction float64 }

func workloadKey(protocol, address string) string { return protocol + "|" + strings.ToLower(address) }

func (a *flowActivity) record(down bool, n int) {
	if n <= 0 {
		return
	}
	a.bytes.Add(int64(n))
	if down {
		a.received.Add(int64(n))
	} else {
		a.sent.Add(int64(n))
	}
}

func (s *Scheduler) learnWorkloadLocked(a *flowActivity) {
	if a == nil || a.key == "" {
		return
	}
	down, up := a.received.Load(), a.sent.Load()
	total := down + up
	if total <= 0 {
		return
	}
	if s.history == nil {
		s.history = make(map[string]workloadHistory)
	}
	h, exists := s.history[a.key]
	if !exists {
		if previous := s.historyKeys[s.historyNext]; previous != "" {
			delete(s.history, previous)
		}
		s.historyKeys[s.historyNext] = a.key
		s.historyNext = (s.historyNext + 1) % workloadHistoryLimit
	}
	size := math.Max(64<<10, math.Min(64<<20, float64(total)))
	fraction := float64(down) / float64(total)
	// Do not promote a destination based on handshakes or nearly balanced flows.
	switch {
	case total >= 64<<10 && fraction >= 1-confidentMinority:
		h.directionStreak = min(directionConfidence, max(0, h.directionStreak)+1)
	case total >= 64<<10 && fraction <= confidentMinority:
		h.directionStreak = max(-directionConfidence, min(0, h.directionStreak)-1)
	default:
		h.directionStreak = 0
	}
	if h.Samples == 0 {
		h.Bytes, h.DownloadFraction = size, fraction
	} else {
		h.Bytes += .25 * (size - h.Bytes)
		h.DownloadFraction += .25 * (fraction - h.DownloadFraction)
	}
	if h.Samples < math.MaxUint32 {
		h.Samples++
	}
	s.history[a.key] = h
}

func (s *Scheduler) finishFlow(a *flowActivity) {
	if a == nil || a.finished.Swap(true) {
		return
	}
	s.mu.Lock()
	s.learnWorkloadLocked(a)
	s.mu.Unlock()
}

func (s *Scheduler) forecastLocked(key string, f Family) workloadForecast {
	result := workloadForecast{Bytes: defaultWorkloadBytes, DownloadFraction: .5}
	if h, ok := s.history[key]; ok && h.Samples > 0 {
		result.Bytes, result.DownloadFraction = h.Bytes, h.DownloadFraction
		// A busy download on another endpoint should not turn a consistently
		// uploading destination into a predicted download (and vice versa).
		// On a role switch the long-run EWMA can still be on the wrong
		// side of 50%. Bound it by the range all recent samples support.
		switch h.directionStreak {
		case directionConfidence:
			result.DownloadFraction = max(1-confidentMinority, result.DownloadFraction)
			return result
		case -directionConfidence:
			result.DownloadFraction = min(confidentMinority, result.DownloadFraction)
			return result
		}
	}
	// Cold or inconsistent endpoints follow a strong family phase. Mixed/idle
	// traffic uses endpoint history when available, otherwise a balanced prior.
	switch s.phase[f] {
	case TrafficDownload:
		result.DownloadFraction = 1
	case TrafficUpload:
		result.DownloadFraction = 0
	}
	return result
}

// completionScoreLocked estimates transfer time from available bandwidth and
// pending reservations. It never inspects encrypted payloads or claims to know
// the final size of a future request. CPU evaluation is a few scalar operations
// per adapter, while relaying and probing continue on independent goroutines.
func (s *Scheduler) completionScoreLocked(sl *Slot, f Family, forecast workloadForecast) (float64, bool) {
	policy := s.policies[sl.key]
	seconds := 0.0
	if forecast.DownloadFraction > 0 {
		down, ok := s.forecastCapacity(sl, f, 0, policy.DownloadMbps)
		if !ok {
			return 0, false
		}
		seconds += forecast.Bytes * forecast.DownloadFraction / s.availableBandwidthLocked(sl, f, 0, down)
	}
	if forecast.DownloadFraction < 1 {
		up, ok := s.forecastCapacity(sl, f, 1, policy.UploadMbps)
		if !ok {
			return 0, false
		}
		seconds += forecast.Bytes * (1 - forecast.DownloadFraction) / s.availableBandwidthLocked(sl, f, 1, up)
	}
	// Probe destinations can differ from the app's server. Keep their influence
	// bounded in speed mode; the explicit latency preset uses the full RTT.
	seconds += math.Min(.05, sl.rtt[f].Seconds())
	return seconds, true
}

func (s *Scheduler) availableBandwidthLocked(sl *Slot, f Family, d int, capacity float64) float64 {
	if capacity <= 0 {
		return 0
	}
	connecting := max(int64(0), sl.actF[f].Load()-int64(len(sl.flows[f])))
	pending := float64(connecting) + sl.pendingWork[f]
	workload := float64(sl.sampledBusy[f]) + pending
	rate, physical := sl.rateIn[f], sl.linkRateIn
	if d == 1 {
		rate, physical = sl.rateOut[f], sl.linkRateOut
	}
	// Other address families and applications bound directly to the adapter also
	// consume its bandwidth. They cannot be represented by our own flow count.
	external := math.Max(0, physical-rate)
	capacity = math.Max(capacity*.01, capacity-external)
	if connecting == 0 && sl.busyCount[f] == 0 {
		rate = 0
	}
	return math.Max(math.Max(0, capacity-rate)/(pending+1), capacity/(workload+1))
}

func (s *Scheduler) WorkloadModels() int { s.mu.Lock(); defer s.mu.Unlock(); return len(s.history) }

func (s *Scheduler) forecastCapacity(sl *Slot, f Family, d int, hint float64) (float64, bool) {
	if hint <= 0 && sl.bandwidthSamples[f][d] < 3 {
		return 0, false
	}
	c := capacityWithHint(sl, f, d, hint)
	return c, c >= minMeasuredPeak
}

func (s *Scheduler) forecastReadyLocked(f Family, forecast workloadForecast, now time.Time) bool {
	live := 0
	for _, sl := range s.slots {
		p := s.policies[sl.key]
		if !bandwidthEligibleAt(sl, f, p, now) {
			continue
		}
		live++
		if forecast.DownloadFraction > 0 {
			if _, ok := s.forecastCapacity(sl, f, 0, p.DownloadMbps); !ok {
				return false
			}
		}
		if forecast.DownloadFraction < 1 {
			if _, ok := s.forecastCapacity(sl, f, 1, p.UploadMbps); !ok {
				return false
			}
		}
	}
	return live > 0
}
