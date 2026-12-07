   10 REM cap-rnd: the random numbers after RND(-1)
   20 X=RND(-1)
   30 PRINT X
   40 PRINT ~?&D;" ";~?&E;" ";~?&F;" ";~?&10;" ";~?&11
   50 FOR I=1 TO 5:PRINT RND:NEXT
   60 FOR I=1 TO 5:PRINT RND(1):NEXT
   70 FOR I=1 TO 5:PRINT RND(6):NEXT
   80 A=RND(1):PRINT RND(0)=A
   90 PRINT RND(0)
