# Quick benchmark recovery

- Compact is the default for `lg test benchmark quick`; `quick full` is optional.
- Wait for stable geometry and automatically retry only an incomplete stage without resetting the deadline. Slow sample intervals do not pause quick mode.
- Show a directly actionable Resume row after manual pause; preserve completed stages and checkpoints.
- Omit synchronous GPU memory queries from quick measurement to reduce instrumentation interference on older GPUs. Other performance metrics remain.
