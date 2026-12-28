package main

import (
	"bytes"
	"encoding/json"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"sort"
	"sync"
	"time"
)

type session struct {
	Access string
	Path   string
}

type workload struct {
	Sessions      []session
	Rate          int
	Seconds       int
	WarmupRate    int
	WarmupSeconds int
}

type sample struct {
	latency time.Duration
	sendLag time.Duration
	status  int
}

func run(client *http.Client, sessions []session, rate, seconds, offset int) []sample {
	samples := make([]sample, rate*seconds)
	start := time.Now().Add(20 * time.Millisecond)
	const clients = 384
	var pending sync.WaitGroup
	for first := range clients {
		pending.Add(1)
		go func(first int) {
			defer pending.Done()
			for i := first; i < len(samples); i += clients {
				scheduled := start.Add(time.Duration(i) * time.Second / time.Duration(rate))
				if ahead := time.Until(scheduled); ahead > 0 {
					time.Sleep(ahead)
				}
				samples[i].sendLag = time.Since(scheduled)
				s := sessions[i%len(sessions)]
				sequence := i + 1 + offset
				body := bytes.NewBufferString(fmt.Sprintf("{\"sequence\":%d,\"positionMs\":%d}", sequence, 1000+sequence))
				req, err := http.NewRequest("POST", "http://proxy:8080"+s.Path, body)
				if err != nil {
					continue
				}
				req.Header.Set("Authorization", "Bearer "+s.Access)
				req.Header.Set("Content-Type", "application/json")
				response, err := client.Do(req)
				if err == nil {
					samples[i].status = response.StatusCode
					io.Copy(io.Discard, response.Body)
					response.Body.Close()
				}
				samples[i].latency = time.Since(scheduled)
			}
		}(first)
	}
	pending.Wait()
	return samples
}

func p95(samples []sample, field func(sample) time.Duration) float64 {
	values := make([]time.Duration, len(samples))
	for i, s := range samples {
		values[i] = field(s)
	}
	sort.Slice(values, func(i, j int) bool { return values[i] < values[j] })
	return float64(values[(len(values)*95+99)/100-1]) / float64(time.Millisecond)
}

func main() {
	var load workload
	if err := json.NewDecoder(os.Stdin).Decode(&load); err != nil || len(load.Sessions) == 0 ||
		load.Rate <= 0 || load.Seconds <= 0 || load.WarmupRate <= 0 || load.WarmupSeconds <= 0 {
		panic("Invalid workload")
	}

	transport := &http.Transport{
		DialContext:         (&net.Dialer{Timeout: time.Second, KeepAlive: time.Minute}).DialContext,
		MaxIdleConns:        768,
		MaxIdleConnsPerHost: 768,
		IdleConnTimeout:     time.Minute,
		DisableCompression:  true,
	}
	defer transport.CloseIdleConnections()
	client := &http.Client{Transport: transport, Timeout: 5 * time.Second}

	run(client, load.Sessions, load.WarmupRate, load.WarmupSeconds, 0)
	samples := run(client, load.Sessions, load.Rate, load.Seconds, load.WarmupRate*load.WarmupSeconds)
	statuses := make(map[int]int)
	for _, s := range samples {
		statuses[s.status]++
	}
	json.NewEncoder(os.Stdout).Encode(map[string]any{
		"sent":         len(samples),
		"statuses":     statuses,
		"p95Ms":        p95(samples, func(s sample) time.Duration { return s.latency }),
		"p95SendLagMs": p95(samples, func(s sample) time.Duration { return s.sendLag }),
	})
}
