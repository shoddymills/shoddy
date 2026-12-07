   10 REM cap-asm: the assembler's listing
   20 DIM C% 40
   30 FOR pass=0 TO 3 STEP 3
   40 P%=C%
   50 [OPT pass
   60 LDA #65
   70 JSR &FFEE
   80 .loop
   90 INX
  100 BNE loop
  110 RTS
  120 EQUB 1:EQUW &1234:EQUD &12345678:EQUS "HI"
  130 ]
  140 NEXT
  150 PRINT ~P%-C%
  160 PRINT ~loop-C%
