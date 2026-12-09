# Quick combined benchmark

- `lg test benchmark quick` runs all 21 existing modes at full window size in one pass (4m54s nominal); `quick compact` selects compact size.
- A 350-second uninterrupted run limit exports partial results if exceeded; a blocked UI can delay deadline handling.
- One JSON report includes timing and diagnostic snapshot; CSV and text exports remain available.
- Short screening does not create an automatic recommendation; original settings are restored. Long/repeat tests remain available for targeted confirmation.
