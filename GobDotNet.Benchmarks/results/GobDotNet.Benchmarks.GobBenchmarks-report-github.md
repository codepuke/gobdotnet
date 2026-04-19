```

BenchmarkDotNet v0.15.8, macOS Tahoe 26.4.1 (25E253) [Darwin 25.4.0]
Apple M3 Max, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.201
  [Host]    : .NET 10.0.5 (10.0.5, 10.0.526.15411), Arm64 RyuJIT armv8.0-a
  .NET 10.0 : .NET 10.0.5 (10.0.5, 10.0.526.15411), Arm64 RyuJIT armv8.0-a

Job=.NET 10.0  Runtime=.NET 10.0  Toolchain=net10.0  
IterationCount=3  LaunchCount=1  WarmupCount=3  

```
| Method                    | Mean         | Error         | StdDev     | Gen0    | Gen1   | Allocated |
|-------------------------- |-------------:|--------------:|-----------:|--------:|-------:|----------:|
| Gob_Encode_Scalar_Int     |    161.28 ns |    153.375 ns |   8.407 ns |  0.2418 | 0.0005 |   1.98 KB |
| Gob_Decode_Scalar_Int     |    209.98 ns |      5.602 ns |   0.307 ns |  0.2131 | 0.0007 |   1.74 KB |
| Json_Encode_Scalar_Int    |     85.94 ns |      0.564 ns |   0.031 ns |  0.1549 | 0.0005 |   1.27 KB |
| Json_Decode_Scalar_Int    |    122.67 ns |      2.196 ns |   0.120 ns |  0.3116 | 0.0002 |   2.55 KB |
| Gob_Encode_Scalar_String  |    182.82 ns |      7.276 ns |   0.399 ns |  0.2725 | 0.0010 |   2.23 KB |
| Gob_Decode_Scalar_String  |    241.68 ns |      9.589 ns |   0.526 ns |  0.2618 | 0.0010 |   2.14 KB |
| Json_Encode_Scalar_String |    124.33 ns |     22.519 ns |   1.234 ns |  0.1674 | 0.0005 |   1.37 KB |
| Json_Decode_Scalar_String |    178.23 ns |     14.855 ns |   0.814 ns |  0.3269 | 0.0014 |   2.67 KB |
| Gob_Encode_Struct_Point   |    439.04 ns |      1.573 ns |   0.086 ns |  0.4244 | 0.0019 |   3.47 KB |
| Gob_Decode_Struct_Point   |    555.26 ns |     40.484 ns |   2.219 ns |  0.4463 | 0.0019 |   3.65 KB |
| Json_Encode_Struct_Point  |    138.81 ns |      3.272 ns |   0.179 ns |  0.1576 | 0.0002 |   1.29 KB |
| Json_Decode_Struct_Point  |    335.67 ns |      1.227 ns |   0.067 ns |  0.4234 | 0.0033 |   3.46 KB |
| Gob_Encode_Struct_Nested  |  1,058.26 ns |     58.496 ns |   3.206 ns |  0.7877 | 0.0038 |   6.45 KB |
| Gob_Decode_Struct_Nested  |  1,648.61 ns |     25.554 ns |   1.401 ns |  1.2321 | 0.0172 |  10.08 KB |
| Json_Encode_Struct_Nested |    308.87 ns |     20.608 ns |   1.130 ns |  0.2074 | 0.0005 |    1.7 KB |
| Json_Decode_Struct_Nested |    875.20 ns |     27.565 ns |   1.511 ns |  0.6638 | 0.0067 |   5.42 KB |
| Gob_Encode_Slice_1000     | 15,488.88 ns |    397.468 ns |  21.787 ns |  6.8359 | 0.6714 |  55.88 KB |
| Gob_Decode_Slice_1000     | 10,000.85 ns |    489.791 ns |  26.847 ns |  6.1340 | 0.6714 |  50.13 KB |
| Json_Encode_Slice_1000    | 17,119.20 ns |  1,548.186 ns |  84.861 ns |  4.9133 | 0.1526 |  40.15 KB |
| Json_Decode_Slice_1000    | 29,012.63 ns |    835.984 ns |  45.823 ns |  5.1270 | 0.2136 |  41.96 KB |
| Gob_Encode_Map_1000       | 35,430.11 ns |  1,664.892 ns |  91.258 ns | 20.5688 | 1.8311 | 168.21 KB |
| Gob_Decode_Map_1000       | 55,532.93 ns |  2,701.977 ns | 148.104 ns | 27.2827 | 7.2632 | 223.45 KB |
| Json_Encode_Map_1000      | 31,307.45 ns |  3,646.869 ns | 199.897 ns |  9.8877 | 1.0376 |  81.29 KB |
| Json_Decode_Map_1000      | 77,604.51 ns | 11,654.078 ns | 638.799 ns | 19.8975 | 4.8828 | 163.85 KB |
| Gob_RoundTrip_Mixed       |  1,381.97 ns |     18.502 ns |   1.014 ns |  0.9842 | 0.0057 |   8.04 KB |
| Json_RoundTrip_Mixed      |    875.76 ns |     62.481 ns |   3.425 ns |  0.7076 | 0.0095 |   5.78 KB |
