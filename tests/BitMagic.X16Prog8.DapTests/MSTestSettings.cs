// each test starts its own X16D; a few at once is fine
[assembly: Parallelize(Workers = 4, Scope = ExecutionScope.MethodLevel)]
