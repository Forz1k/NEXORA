"""Audit contract tests. These generated samples are never QA measurements."""
from pathlib import Path
import runpy
import unittest

API = runpy.run_path(str(Path(__file__).resolve().parents[2]/"setup/physical-v20/verify-desktop-resources-v20.py"))
SOURCE,TREE,RUN="a"*40,"b"*40,"c"*32
HOST,WORKER="1"*17,"2"*17


def owned(role,pid,generation,cpu):
    return {"role":role,"pid":pid,"creationFileTime":generation,"cpu100ns":cpu,"workingSetBytes":1024,
            "privateBytes":512,"handles":1,"threads":1,"gpuLoad":None,"vramBytes":None,
            "gpuStatus":"NOT_MEASURED_BY_THIS_SAMPLER"}


def trace():
    header={"kind":"header","schema":"nexora.desktop.resource-observation.v20","sourceCommit":SOURCE,"sourceTree":TREE,
            "runId":RUN,"physicalAcceptance":False,"gpuStatus":"NOT_MEASURED","decoderFramesStatus":"SEPARATE_RENDER_TRACE_REQUIRED",
            "secondsRequested":10,"stepSeconds":2,"hostPid":1,"workerPid":2,"hostGeneration":HOST,"workerGeneration":WORKER}
    samples=[{"kind":"sample","seq":i,"elapsedMs":2000*i,"missed":0,"studio":[],
             "nativeHost":owned("native-host",1,HOST,i+1),"desktopWorker":owned("desktop-worker",2,WORKER,i+1)}
             for i in range(6)]
    samples[3]["studio"].append(owned("studio",3,"3"*17,8))
    footer={"kind":"footer","status":"COMPLETE_SAMPLING_ONLY","physicalAcceptance":False,"elapsedMs":10005,"missed":0,"samples":6}
    return [header,*samples,footer]


class TestDesktopResourceGate(unittest.TestCase):
    def audit(self,rows,run=RUN):
        return API["audit"](rows,SOURCE,TREE,run,10,2)

    def test_complete_sampling_does_not_assert_visual_or_hardware_acceptance(self):
        r=self.audit(trace())
        self.assertEqual(r["status"],"COMPLETE_SAMPLING_ONLY")
        self.assertIs(r["physicalAcceptance"],False)
        self.assertEqual(r["studioPresentSamples"],1)
        self.assertEqual(r["cpuDelta100ns"]["nativeHost"],5)
        self.assertEqual(r["counters"]["sumObserved"]["privateBytes"]["peakSample"],1536)

    def test_wrong_run_or_process_generation_is_rejected(self):
        with self.assertRaises(ValueError): self.audit(trace(),"d"*32)
        rows=trace();rows[3]["nativeHost"]["creationFileTime"]="9"*17
        with self.assertRaises(ValueError): self.audit(rows)

    def test_truncated_or_early_success_is_not_complete(self):
        rows=trace()
        with self.assertRaises(ValueError): self.audit(rows[:-1])
        rows[-1]["samples"]=5
        self.assertEqual(self.audit([*rows[:-2],rows[-1]])["status"],"INCOMPLETE")

    def test_discontinuous_samples_and_tampered_gpu_cpu_are_rejected(self):
        rows=trace()
        rows[1]["elapsedMs"]=2000
        with self.assertRaises(ValueError): self.audit(rows)
        rows=trace()
        rows[3]["nativeHost"]["gpuLoad"]=87
        with self.assertRaises(ValueError): self.audit(rows)
        rows=trace()
        rows[4]["nativeHost"]["cpu100ns"]=2
        with self.assertRaises(ValueError): self.audit(rows)

    def test_duplicate_fields_rejected(self):
        with self.assertRaises(ValueError): API["object_only"]([("a",1),("a",2)])
